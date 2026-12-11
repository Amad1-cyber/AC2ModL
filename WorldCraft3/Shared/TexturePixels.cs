using System.Drawing;
using AC2RE.Definitions;
using PixelFormat = AC2RE.Definitions.PixelFormat;

namespace WorldCraft3;

internal static class TexturePixels
{
    private static (int R, int G, int B) Rgb(ushort value) => (((value >> 11) & 31) * 255 / 31, ((value >> 5) & 63) * 255 / 63, (value & 31) * 255 / 31);

    public static bool Supported(RenderSurface surface) => surface.width is > 0 and <= 4096 && surface.height is > 0 and <= 4096 &&
        surface.pixelFormat is PixelFormat.DXT1 or PixelFormat.DXT3 or PixelFormat.DXT5 or PixelFormat.R8G8B8 or
            PixelFormat.A8R8G8B8 or PixelFormat.X8R8G8B8;

    public static byte[]? Decode(RenderSurface s, byte[] bytes)
    {
        if (!Supported(s)) return null;
        var expected = s.pixelFormat switch
        {
            PixelFormat.DXT1 => ((s.width + 3) / 4) * ((s.height + 3) / 4) * 8,
            PixelFormat.DXT3 or PixelFormat.DXT5 => ((s.width + 3) / 4) * ((s.height + 3) / 4) * 16,
            PixelFormat.R8G8B8 => s.width * s.height * 3,
            _ => s.width * s.height * 4
        };
        if (bytes.Length != expected) return null;

        var bgra = new byte[checked((int)(s.width * s.height * 4))];
        void Set(int x, int y, Color c)
        {
            var p = (y * (int)s.width + x) * 4;
            bgra[p] = c.B; bgra[p + 1] = c.G; bgra[p + 2] = c.R; bgra[p + 3] = c.A;
        }
        var dxt = s.pixelFormat is PixelFormat.DXT1 or PixelFormat.DXT3 or PixelFormat.DXT5;
        if (!dxt)
        {
            var stride = s.pixelFormat == PixelFormat.R8G8B8 ? 3 : 4;
            for (var y = 0; y < s.height; y++) for (var x = 0; x < s.width; x++)
            {
                var i = ((int)y * (int)s.width + (int)x) * stride;
                Set((int)x, (int)y, Color.FromArgb(s.pixelFormat == AC2RE.Definitions.PixelFormat.A8R8G8B8 ? bytes[i + 3] : 255, bytes[i + 2], bytes[i + 1], bytes[i]));
            }
            return bgra;
        }
        var blockSize = s.pixelFormat == PixelFormat.DXT1 ? 8 : 16;
        var offset = 0;
        for (var by = 0; by < s.height; by += 4) for (var bx = 0; bx < s.width; bx += 4, offset += blockSize)
        {
            var at = offset + (blockSize == 8 ? 0 : 8);
            var c0 = BitConverter.ToUInt16(bytes, at); var c1 = BitConverter.ToUInt16(bytes, at + 2);
            var p = new[] { Rgb(c0), Rgb(c1), (0, 0, 0), (0, 0, 0) };
            var four = s.pixelFormat != PixelFormat.DXT1 || c0 > c1;
            (int, int, int) Mix(int a, int b, int denominator) => ((p[0].Item1 * a + p[1].Item1 * b) / denominator,
                (p[0].Item2 * a + p[1].Item2 * b) / denominator, (p[0].Item3 * a + p[1].Item3 * b) / denominator);
            p[2] = four ? Mix(2, 1, 3) : Mix(1, 1, 2); p[3] = four ? Mix(1, 2, 3) : (0, 0, 0);
            var indices = BitConverter.ToUInt32(bytes, at + 4);
            var alphaPalette = new int[8]; ulong alphaIndices = 0;
            if (s.pixelFormat == PixelFormat.DXT5)
            {
                alphaPalette[0] = bytes[offset]; alphaPalette[1] = bytes[offset + 1];
                var count = alphaPalette[0] > alphaPalette[1] ? 7 : 5;
                for (var i = 1; i < count; i++) alphaPalette[i + 1] = ((count - i) * alphaPalette[0] + i * alphaPalette[1]) / count;
                if (count == 5) { alphaPalette[6] = 0; alphaPalette[7] = 255; }
                for (var i = 0; i < 6; i++) alphaIndices |= (ulong)bytes[offset + 2 + i] << (8 * i);
            }
            for (var n = 0; n < 16; n++)
            {
                var x = bx + n % 4; var y = by + n / 4; if (x >= s.width || y >= s.height) continue;
                var index = (int)((indices >> (2 * n)) & 3); var c = p[index];
                var alpha = !four && index == 3 ? 0 : 255;
                if (s.pixelFormat == PixelFormat.DXT3) alpha = ((bytes[offset + n / 2] >> (4 * (n % 2))) & 15) * 17;
                if (s.pixelFormat == PixelFormat.DXT5) alpha = alphaPalette[(alphaIndices >> (3 * n)) & 7];
                Set(x, y, Color.FromArgb(alpha, c.Item1, c.Item2, c.Item3));
            }
        }
        return bgra;
    }
}
