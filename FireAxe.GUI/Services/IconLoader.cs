using System.Buffers.Binary;
using AwAUI;
using AwAUI.Graphics;
using AwAUI.Imaging;

namespace FireAxe.AwAUIApp.Services;

internal static class IconLoader
{
    public static Bitmap? TryLoadAppIcon()
    {
        try
        {
            using var icon = typeof(IconLoader).Assembly.GetManifestResourceStream("FireAxe.AppLogo.ico");
            if (icon is null) return null;
            byte[] data = new byte[checked((int)icon.Length)];
            icon.ReadExactly(data);
            if (data.Length < 6) return null;
            ushort count = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(4, 2));
            if (count == 0 || data.Length < 6 + count * 16) return null;

            int bestPngOffset = -1, bestPngSize = 0, bestPngEdge = 0;
            int bestBmpOffset = -1, bestBmpSize = 0, bestBmpEdge = 0;

            for (int i = 0; i < count; i++)
            {
                int entry = 6 + i * 16;
                int w = data[entry] == 0 ? 256 : data[entry];
                int h = data[entry + 1] == 0 ? 256 : data[entry + 1];
                int size = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 8, 4));
                int offset = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(entry + 12, 4));
                if (offset < 0 || size <= 8 || offset + size > data.Length) continue;
                int edge = Math.Max(w, h);

                bool isPng = data[offset] == 0x89 && data[offset + 1] == 0x50 && data[offset + 2] == 0x4E && data[offset + 3] == 0x47;
                if (isPng)
                {
                    if (bestPngOffset < 0 || Math.Abs(edge - 64) < Math.Abs(bestPngEdge - 64))
                    {
                        bestPngOffset = offset;
                        bestPngSize = size;
                        bestPngEdge = edge;
                    }
                }
                else if (bestBmpOffset < 0 || Math.Abs(edge - 64) < Math.Abs(bestBmpEdge - 64))
                {
                    bestBmpOffset = offset;
                    bestBmpSize = size;
                    bestBmpEdge = edge;
                }
            }

            if (bestPngOffset >= 0)
            {
                return ImageDecoder.Decode(data.AsSpan(bestPngOffset, bestPngSize).ToArray());
            }

            if (bestBmpOffset >= 0 && bestBmpSize >= 40)
            {
                var dib = data.AsSpan(bestBmpOffset, bestBmpSize);
                int headerSize = BinaryPrimitives.ReadInt32LittleEndian(dib.Slice(0, 4));
                int w = BinaryPrimitives.ReadInt32LittleEndian(dib.Slice(4, 4));
                int rawH = BinaryPrimitives.ReadInt32LittleEndian(dib.Slice(8, 4));
                int h = Math.Abs(rawH) / 2;
                ushort bpp = BinaryPrimitives.ReadUInt16LittleEndian(dib.Slice(14, 2));
                if (w > 0 && h > 0 && bpp == 32 && headerSize >= 40 && headerSize + w * h * 4 <= dib.Length)
                {
                    var bmp = new Bitmap(new PixelSize(w, h), PixelFormat.Rgba8888);
                    var pixels = dib.Slice(headerSize);
                    for (int y = 0; y < h; y++)
                    {
                        int srcY = rawH > 0 ? h - 1 - y : y;
                        var src = pixels.Slice(srcY * w * 4, w * 4);
                        var dst = bmp.GetRow(y);
                        for (int x = 0; x < w; x++)
                        {
                            int o = x * 4;
                            dst[o] = src[o + 2];
                            dst[o + 1] = src[o + 1];
                            dst[o + 2] = src[o];
                            dst[o + 3] = src[o + 3];
                        }
                    }
                    return bmp;
                }
            }
        }
        catch { }
        return null;
    }
}
