using static System.Buffers.Binary.BinaryPrimitives;

namespace FireAxe;

internal static class SourceHeaders
{
    private static int Int(ReadOnlySpan<byte> data, int offset) => ReadInt32LittleEndian(data[offset..]);
    private static int Short(ReadOnlySpan<byte> data, int offset) => ReadUInt16LittleEndian(data[offset..]);

    public static int Bones(ReadOnlySpan<byte> data) =>
        data.StartsWith("IDST"u8) && Int(data, 4) is >= 44 and <= 53 && Int(data, 156) is >= 0 and <= 4096
            ? Int(data, 156) : 0;

    public static int Vertices(ReadOnlySpan<byte> data) =>
        data.StartsWith("IDSV"u8) && Int(data, 4) == 4 && Int(data, 12) is >= 1 and <= 8
            ? Math.Max(0, Int(data, 16)) : 0;

    private static readonly string[] Formats =
    [
        "RGBA8888", "ABGR8888", "RGB888", "BGR888", "RGB565", "I8", "IA88", "P8", "A8",
        "RGB888_BLUESCREEN", "BGR888_BLUESCREEN", "ARGB8888", "BGRA8888", "DXT1", "DXT3",
        "DXT5", "BGRX8888", "BGR565", "BGRX5551", "BGRA4444", "DXT1_ONEBITALPHA", "BGRA5551",
        "UV88", "UVWQ8888", "RGBA16161616F", "RGBA16161616", "UVLX8888", "R32F", "RGB323232F", "RGBA32323232F"
    ];

    public static VpkTextureUsage? Texture(string path, ReadOnlySpan<byte> data)
    {
        if (data.Length < 64 || !data.StartsWith("VTF\0"u8) || Int(data, 4) != 7 ||
            Int(data, 8) is < 0 or > 5 || Int(data, 12) < 64) return null;
        int width = Short(data, 16), height = Short(data, 18), format = Int(data, 52);
        if (width == 0 || height == 0 || (uint)format >= Formats.Length) return null;
        int flags = Int(data, 20), frames = Math.Max(1, Short(data, 24));
        int levels = (flags & 0x100) != 0 ? 1 : Math.Clamp((int)data[56], 1, 16);
        int depth = 1;
        if (Int(data, 8) >= 2 && Int(data, 12) >= 65)
        {
            if (data.Length < 65) return null;
            depth = Math.Max(1, Short(data, 63));
        }
        int bytes = format switch
        {
            13 or 14 or 15 or 20 => 0,
            5 or 7 or 8 => 1,
            4 or 6 or 17 or 18 or 19 or 21 or 22 => 2,
            2 or 3 or 9 or 10 => 3,
            24 or 25 => 8, 28 => 12, 29 => 16, _ => 4
        };
        long total = 0;
        for (int i = 0; i < levels; i++)
        {
            long w = Math.Max(1, width >> i), h = Math.Max(1, height >> i);
            total += bytes == 0 ? ((w + 3) / 4) * ((h + 3) / 4) * (format is 13 or 20 ? 8 : 16) : w * h * bytes;
        }
        long copies = (long)frames * depth * ((flags & 0x4000) != 0 ? 6 : 1);
        if (total > long.MaxValue / copies) return null;
        return new(path, width, height, Formats[format], frames, total * copies, bytes >= 3);
    }

    public static long Triangles(ReadOnlySpan<byte> data, CancellationToken token)
    {
        if (data.Length < 36 || Int(data, 0) != 7) return 0;
        int budget = 1_000_000;
        // Some exporters extend the group only, others also append topology to each strip.
        ReadOnlySpan<(int Group, int Strip)> layouts = [(25, 27), (33, 35), (33, 27)];
        long? fallback = null;
        foreach (var layout in layouts)
        {
            long total = 0;
            bool hasEmpty = false;
            if (!Walk(data, 0, 0, layout, ref budget, ref total, ref hasEmpty, token)) continue;
            // A shorter stride can land on zero-filled topology fields in an extended header.
            if (!hasEmpty) return total;
            fallback ??= total;
        }
        return fallback ?? 0;
    }

    // Each count/relative-offset pair addresses an array within the same file.
    // The recursion depth is fixed by the six packed Source structures.
    private static bool Walk(ReadOnlySpan<byte> data, int parent, int level, (int Group, int Strip) layout,
        ref int budget, ref long total, ref bool hasEmpty, CancellationToken token)
    {
        int field = level switch { 0 => 28, 5 => 16, _ => 0 };
        int stride = level switch { 0 or 1 => 8, 2 => 12, 3 => 9, 4 => layout.Group, _ => layout.Strip };
        int count = Int(data, parent + field), offset = Int(data, parent + field + 4);
        if (count == 0)
        {
            if (level == 5) hasEmpty = true;
            return true;
        }
        if (count < 0 || offset < (level switch { 0 => 36, 3 => 12, 4 => 9, 5 => layout.Group, _ => 8 }) || offset > data.Length - parent) return false;
        int first = parent + offset;
        if (count > (data.Length - first) / stride) return false;
        if (level == 2) count = 1; // LOD0 only
        for (int i = 0; i < count; i++)
        {
            if (--budget < 0) return false;
            if ((budget & 1023) == 0) token.ThrowIfCancellationRequested();
            int item = first + i * stride;
            if (level < 5)
            {
                if (!Walk(data, item, level + 1, layout, ref budget, ref total, ref hasEmpty, token)) return false;
                continue;
            }
            int indices = Int(data, item);
            int indexOffset = Int(data, item + 4);
            int numVerts = Int(data, item + 8);
            int vertOffset = Int(data, item + 12);
            short numBones = ReadInt16LittleEndian(data[(item + 16)..]);
            int flags = data[item + 18];
            if (indices < 0 || indexOffset < 0 || numVerts < 0 || vertOffset < 0 ||
                numBones < 0 || (flags & ~3) != 0) return false;
            if ((flags & 1) != 0) total += indices / 3;
            else if ((flags & 2) != 0) total += Math.Max(0, indices - 2);
            else if (indices != 0) return false;
            else hasEmpty = true;
        }
        return true;
    }
}
