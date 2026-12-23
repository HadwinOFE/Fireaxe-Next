using System.Collections;
using System.Text;

namespace FireAxe;

public enum ConflictLineKind { Same, Removed, Added, Changed, Empty }
public sealed record ConflictTextCell(int? Number, string Text, ConflictLineKind Kind)
{
    public bool Removed => Kind == ConflictLineKind.Removed;
    public bool Added => Kind == ConflictLineKind.Added;
    public bool Changed => Kind == ConflictLineKind.Changed;
    public bool Empty => Kind == ConflictLineKind.Empty;
}
public sealed record ConflictTextLine(ConflictTextCell Left, ConflictTextCell Right);
public sealed record ConflictTextResult(string LeftName, string RightName, IReadOnlyList<ConflictTextLine> Lines);

public static class VpkConflictTextDiff
{
    internal const int MaxBytes = 256 * 1024;

    public static bool Supports(string file) => Path.GetExtension(file).ToLowerInvariant() is
        ".txt" or ".cfg" or ".vmt" or ".res" or ".nut" or ".vdf" or ".kv" or ".ini" or ".json" or ".xml";

    public static Task<ConflictTextResult?> LoadAsync(string file, ConflictParticipant[] participants, CancellationToken token)
    {
        var snapshot = participants.ToArray();
        return Task.Run<ConflictTextResult?>(() =>
        {
            if (!Supports(file) || snapshot.Length < 2) return null;
            try
            {
                var first = Decode(VpkConflictContentComparer.ReadText(snapshot[0], file, token));
                for (int i = 1; i < snapshot.Length; i++)
                {
                    var other = Decode(VpkConflictContentComparer.ReadText(snapshot[i], file, token));
                    if (first.SequenceEqual(other) && i < snapshot.Length - 1) continue;
                    return new ConflictTextResult(snapshot[0].Name, snapshot[i].Name, Align(first, other, token));
                }
            }
            catch (Exception ex) when (ex is InvalidDataException or DecoderFallbackException) { }
            return null;
        }, token);
    }

    internal static string[] Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxBytes) throw new InvalidDataException();
        Encoding encoding = new UTF8Encoding(false, true);
        if (data.StartsWith(Encoding.UTF8.Preamble)) data = data[3..];
        else if (data.StartsWith(Encoding.Unicode.Preamble) || data.StartsWith(Encoding.BigEndianUnicode.Preamble))
        {
            encoding = new UnicodeEncoding(data[0] == 0xfe, false, true);
            data = data[2..];
        }
        var text = encoding.GetString(data);
        if (text.Any(c => c == '\ufffd' || char.IsControl(c) && c is not ('\t' or '\r' or '\n')))
            throw new InvalidDataException();
        using var reader = new StringReader(text);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            if (lines.Count >= 5000) throw new InvalidDataException();
            lines.Add(line);
        }
        return lines.ToArray();
    }

    // LCS with one score row and one direction bit per pair (at most 3 MiB).
    internal static List<ConflictTextLine> Align(string[] a, string[] b, CancellationToken token)
    {
        var ids = new Dictionary<string, int>(StringComparer.Ordinal);
        int Id(string s) => ids.TryGetValue(s, out int id) ? id : ids[s] = ids.Count;
        var left = a.Select(Id).ToArray();
        var right = b.Select(Id).ToArray();
        var down = new BitArray(a.Length * b.Length);
        var scores = new int[b.Length + 1];
        for (int i = a.Length - 1; i >= 0; i--)
        {
            token.ThrowIfCancellationRequested();
            int diagonal = 0;
            for (int j = b.Length - 1; j >= 0; j--)
            {
                int below = scores[j];
                if (left[i] == right[j]) scores[j] = diagonal + 1;
                else if (below >= scores[j + 1]) down[i * b.Length + j] = true;
                else scores[j] = scores[j + 1];
                diagonal = below;
            }
        }

        List<ConflictTextLine> rows = [];
        int x = 0, y = 0;
        var empty = new ConflictTextCell(null, "", ConflictLineKind.Empty);
        while (x < a.Length || y < b.Length)
        {
            token.ThrowIfCancellationRequested();
            int startX = x, startY = y;
            while (x < a.Length && y < b.Length && left[x] != right[y])
            {
                if (down[x * b.Length + y]) x++;
                else y++;
            }
            if (x == a.Length || y == b.Length) { x = a.Length; y = b.Length; }
            while (startX < x || startY < y)
            {
                bool both = startX < x && startY < y;
                rows.Add(new(
                    startX == x ? empty : new(startX + 1, a[startX++], both ? ConflictLineKind.Changed : ConflictLineKind.Removed),
                    startY == y ? empty : new(startY + 1, b[startY++], both ? ConflictLineKind.Changed : ConflictLineKind.Added)));
            }
            if (x < a.Length && y < b.Length)
                rows.Add(new(new(x + 1, a[x++], ConflictLineKind.Same), new(y + 1, b[y++], ConflictLineKind.Same)));
        }
        return rows;
    }
}
