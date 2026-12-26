using System.Buffers.Binary;
using System.IO.Hashing;
using System.Text;
using Serilog;

namespace FireAxe;

public sealed record ZipNameOption(int CodePage, string Label, string Path);
public sealed record ZipNamePrompt(string Archive, IReadOnlyList<ZipNameOption> Options);
public sealed record ZipNameSelection(int CodePage, bool ApplyToRemaining);

// SharpCompress 1.0.0 exposes decoded keys only and applies 0x7075 even for a
// mismatched CRC. Read just the naming metadata, never decompress data here.
internal sealed record ZipEntryName(byte[] Bytes, bool Efs, string? Unicode, uint Crc)
{
    private static readonly UTF8Encoding Utf8 = new(false, true);

    public List<ZipNameOption> Options()
    {
        if (Efs)
        {
            string path = Utf8.GetString(Bytes);
            if (Unicode != null && Unicode != path)
                Log.Warning("ZIP Unicode Path conflicts with EFS. Using EFS UTF-8.");
            return [new(65001, "UTF-8", path)];
        }
        if (Unicode != null) return [new(65001, "Unicode Path", Unicode)];
        if (Ascii.IsValid(Bytes)) return [new(20127, "ASCII", Encoding.ASCII.GetString(Bytes))];

        var options = new List<ZipNameOption>();
        Add(Utf8, "UTF-8");
        foreach (var (code, label) in new[] { (936, "GBK / CP936"), (54936, "GB18030"), (932, "Shift-JIS / CP932"), (437, "CP437") })
        {
            var encoding = CodePagesEncodingProvider.Instance.GetEncoding(code,
                EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);
            if (encoding != null) Add(encoding, label);
        }
        return options;

        void Add(Encoding encoding, string label)
        {
            try
            {
                string path = encoding.GetString(Bytes);
                if (encoding.GetBytes(path).AsSpan().SequenceEqual(Bytes) && !options.Any(o => o.Path == path))
                    options.Add(new(encoding.CodePage, label, path));
            }
            catch (ArgumentException) { } // Not a reversible interpretation in this code page.
        }
    }

    // Suggestions only. Interactive imports ask before using an ambiguous name.
    public static ZipNameOption? Suggest(IReadOnlyList<ZipNameOption> options)
    {
        if (options.Count == 1) return options[0];
        return options.FirstOrDefault(o => o.CodePage == 65001)
            ?? options.FirstOrDefault(o => o.CodePage == 932 && o.Path.Any(c => c is >= '\u3040' and <= '\u30ff'))
            ?? options.FirstOrDefault(o => o.CodePage is 936 or 54936
                && o.Path.Count(c => c is >= '\u4e00' and <= '\u9fff') >= 2);
    }

    private static ushort U16(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt16LittleEndian(bytes);
    private static uint U32(ReadOnlySpan<byte> bytes) => BinaryPrimitives.ReadUInt32LittleEndian(bytes);
    private static long Offset(ReadOnlySpan<byte> bytes) => checked((long)BinaryPrimitives.ReadUInt64LittleEndian(bytes));

    public static List<ZipEntryName> ReadDirectory(FileStream stream, int limit, CancellationToken token)
    {
        byte[] Read(long position, int length)
        {
            if (position < 0 || position > stream.Length - length) throw new InvalidDataException("Truncated ZIP metadata.");
            stream.Position = position;
            byte[] data = new byte[length];
            stream.ReadExactly(data);
            return data;
        }

        int tailLength = (int)Math.Min(stream.Length, 22 + ushort.MaxValue);
        var tail = Read(stream.Length - tailLength, tailLength);
        int end = tailLength - 22;
        while (end >= 0 && (U32(tail.AsSpan(end)) != 0x06054b50 || end + 22 + U16(tail.AsSpan(end + 20)) != tailLength)) end--;
        if (end < 0 || U32(tail.AsSpan(end + 4)) != 0) throw new InvalidDataException("Missing or split ZIP directory.");
        long count = U16(tail.AsSpan(end + 10));
        long offset = U32(tail.AsSpan(end + 16));
        long size = U32(tail.AsSpan(end + 12));
        long endOffset = stream.Length - tailLength + end;
        if (count == ushort.MaxValue || offset == uint.MaxValue || size == uint.MaxValue)
        {
            var locator = Read(endOffset - 20, 20);
            if (U32(locator) != 0x07064b50 || U32(locator.AsSpan(16)) != 1) throw new InvalidDataException("Invalid ZIP64 locator.");
            endOffset = Offset(locator.AsSpan(8));
            var zip64 = Read(endOffset, 56);
            if (U32(zip64) != 0x06064b50 || Offset(zip64.AsSpan(16)) != 0) throw new InvalidDataException("Invalid ZIP64 directory.");
            count = Offset(zip64.AsSpan(32));
            size = Offset(zip64.AsSpan(40));
            offset = Offset(zip64.AsSpan(48));
        }
        if (count > limit || offset > endOffset - size || size > 32 * 1024 * 1024)
            throw new InvalidDataException("Invalid or oversized ZIP directory.");

        var names = new List<ZipEntryName>();
        long start = offset;
        long metadataBudget = 32 * 1024 * 1024;
        for (long i = 0; i < count; i++)
        {
            token.ThrowIfCancellationRequested();
            var header = Read(offset, 46);
            if (U32(header) != 0x02014b50 || U16(header.AsSpan(34)) != 0)
                throw new InvalidDataException("Invalid central entry.");
            int nameLength = U16(header.AsSpan(28));
            int extraLength = U16(header.AsSpan(30));
            long local = U32(header.AsSpan(42));
            bool efs = (U16(header.AsSpan(8)) & 0x800) != 0;
            byte[] bytes = Read(offset + 46, nameLength);
            var extra = Read(offset + 46 + nameLength, extraLength);
            offset += 46 + nameLength + extraLength + U16(header.AsSpan(32));
            if (offset > start + size) throw new InvalidDataException("ZIP metadata exceeds directory.");

            string? unicode = null;
            var extended = ReadExtra(extra, bytes, ref unicode);
            if (local == uint.MaxValue)
            {
                int skip = (U32(header.AsSpan(24)) == uint.MaxValue ? 8 : 0) + (U32(header.AsSpan(20)) == uint.MaxValue ? 8 : 0);
                if (extended.Length < skip + 8) throw new InvalidDataException("Missing ZIP64 offset.");
                local = Offset(extended[skip..]);
            }
            var h = Read(local, 30);
            int localExtra = U16(h.AsSpan(28));
            metadataBudget -= nameLength + localExtra;
            if (metadataBudget < 0 || U32(h) != 0x04034b50 || U16(h.AsSpan(26)) != nameLength
                || ((U16(h.AsSpan(6)) & 0x800) != 0) != efs || local + 30 + nameLength + localExtra > start
                || !Read(local + 30, nameLength).AsSpan().SequenceEqual(bytes))
                throw new InvalidDataException("Inconsistent ZIP local name or excessive metadata.");
            ReadExtra(Read(local + 30 + nameLength, localExtra), bytes, ref unicode);
            names.Add(new(bytes, efs, unicode, U32(header.AsSpan(16))));
        }
        stream.Position = 0;
        return names;
    }

    private static ReadOnlySpan<byte> ReadExtra(ReadOnlySpan<byte> extra, byte[] raw, ref string? unicode)
    {
        ReadOnlySpan<byte> zip64 = default;
        uint? nameCrc = null;
        while (extra.Length >= 4)
        {
            int id = U16(extra), length = U16(extra[2..]);
            if (length > extra.Length - 4) throw new InvalidDataException("Invalid ZIP extra length.");
            var payload = extra.Slice(4, length);
            extra = extra[(4 + length)..];
            if (id == 1) zip64 = payload;
            if (id != 0x7075) continue;
            if (length <= 5 || payload[0] != 1 || U32(payload[1..]) != (nameCrc ??= Crc32.HashToUInt32(raw)))
            {
                Log.Warning("Ignoring ZIP Unicode Path with invalid length, version or CRC.");
                continue;
            }
            try
            {
                string path = Utf8.GetString(payload[5..]);
                if (unicode != null && unicode != path) throw new InvalidDataException("Conflicting ZIP Unicode Path fields.");
                unicode = path;
            }
            catch (DecoderFallbackException)
            {
                Log.Warning("Ignoring ZIP Unicode Path with invalid UTF-8.");
            }
        }
        return zip64;
    }
}
