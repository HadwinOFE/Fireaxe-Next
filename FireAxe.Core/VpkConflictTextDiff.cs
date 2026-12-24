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

public enum ConflictTextDiffError { FileTooLarge, TooManyLines, UnsupportedEncoding, ReadFailed }
public sealed record ConflictTextLoadResult(ConflictTextResult? Diff, ConflictTextDiffError? Error)
{
    public int RightIndex { get; init; } = 1;
}

public static class VpkConflictTextDiff
{
    internal const int MaxBytes = 256 * 1024;

    public static bool Supports(string file) => Path.GetExtension(file).ToLowerInvariant() is
        ".txt" or ".cfg" or ".vmt" or ".res" or ".nut" or ".vdf" or ".kv" or ".ini" or ".json" or ".xml";

    public static Task<ConflictTextLoadResult> LoadAsync(string file, ConflictParticipant[] participants,
        CancellationToken token, int leftIndex = 0, int? rightIndex = null)
    {
        var snapshot = participants.ToArray();
        (string[] Lines, ConflictTextDiffError? Error) Read(int index)
        {
            var (data, error) = VpkConflictContentComparer.ReadText(snapshot[index], file, token);
            return error == null ? Decode(data) : ([], error);
        }

        return Task.Run<ConflictTextLoadResult>(() =>
        {
            int right = rightIndex ?? 1;
            if (!Supports(file) || snapshot.Length < 2 || (uint)leftIndex >= snapshot.Length || (uint)right >= snapshot.Length)
                return new(null, ConflictTextDiffError.ReadFailed);
            var left = Read(leftIndex);
            if (left.Error != null) return new(null, left.Error) { RightIndex = right };
            var other = right == leftIndex ? left : Read(right);
            if (rightIndex == null && (other.Error != null || left.Lines.SequenceEqual(other.Lines)))
            {
                // Keep index 1 as the fallback, including its error if no readable alternative differs.
                for (int i = 2; i < snapshot.Length; i++)
                {
                    var candidate = Read(i);
                    if (candidate.Error != null || left.Lines.SequenceEqual(candidate.Lines)) continue;
                    right = i;
                    other = candidate;
                    break;
                }
            }
            if (other.Error != null) return new(null, other.Error) { RightIndex = right };
            var lines = Align(left.Lines, other.Lines, token);
            return new(new(snapshot[leftIndex].Name, snapshot[right].Name, lines), null) { RightIndex = right };
        }, token);
    }

    internal static (string[] Lines, ConflictTextDiffError? Error) Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length > MaxBytes) return ([], ConflictTextDiffError.FileTooLarge);
        Encoding encoding = new UTF8Encoding(false, true);
        if (data.StartsWith(Encoding.UTF8.Preamble)) data = data[3..];
        else if (data.StartsWith(Encoding.Unicode.Preamble) || data.StartsWith(Encoding.BigEndianUnicode.Preamble))
        {
            encoding = new UnicodeEncoding(data[0] == 0xfe, false, true);
            data = data[2..];
        }
        string text;
        try { text = encoding.GetString(data); }
        catch (DecoderFallbackException) { return ([], ConflictTextDiffError.UnsupportedEncoding); }
        if (text.Any(c => c == '\ufffd' || char.IsControl(c) && c is not ('\t' or '\r' or '\n')))
            return ([], ConflictTextDiffError.UnsupportedEncoding);
        using var reader = new StringReader(text);
        var lines = new List<string>();
        while (reader.ReadLine() is { } line)
        {
            if (lines.Count >= 5000) return ([], ConflictTextDiffError.TooManyLines);
            lines.Add(line);
        }
        return (lines.ToArray(), null);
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
