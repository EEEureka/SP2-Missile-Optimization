// Run from the plugin directory using Windows PowerShell.
// & "$env:WINDIR/Microsoft.NET/Framework64/v4.0.30319/csc.exe" /nologo /optimize+ /out:"$env:TEMP/PackTrailLoops.exe" assets\PackTrailLoops.cs
// & "$env:TEMP/PackTrailLoops.exe" ../exports/SP2-Smoke-Original/rgba assets/sp2-trail-loops.png
using System;
using System.Drawing;
using System.Drawing.Imaging;
using System.IO;
using System.Runtime.InteropServices;

internal static class PackTrailLoops
{
    private static readonly string[] Names = { "01_Billow_A", "01_Billow_B", "02_Veil_A", "02_Veil_B" };
    private const int Frames = 25, TileWidth = 144, TileHeight = 288;
    private const int Width = TileWidth * (Frames + 1), Height = TileHeight * 4;
    // Match the shared unit quad's inset of 2/96 on each edge.
    private const int BorderX = 3, BorderY = 6;
    private const int InnerWidth = TileWidth - 2 * BorderX, InnerHeight = TileHeight - 2 * BorderY;
    private const int SourceWidth = 2048, SourceHeight = 4096;

    private static byte[] Read(string path)
    {
        using (var image = new Bitmap(path))
        {
            if (image.Width != SourceWidth || image.Height != SourceHeight)
                throw new InvalidDataException("Unexpected source size for " + path);
            var bytes = new byte[SourceWidth * SourceHeight * 4];
            var data = image.LockBits(new Rectangle(0, 0, SourceWidth, SourceHeight),
                ImageLockMode.ReadOnly, PixelFormat.Format32bppArgb);
            try { Marshal.Copy(data.Scan0, bytes, 0, bytes.Length); }
            finally { image.UnlockBits(data); }
            return bytes;
        }
    }

    // The original 5x5 grid has fractional boundaries. Use integer overlap weights in
    // units of 1/(5*innerSize) of a source pixel, including both partial edge pixels.
    private static void PackFrame(byte[] source, byte[] atlas, int row, int frame)
    {
        const int dx = 5 * InnerWidth, dy = 5 * InnerHeight;
        const int area = SourceWidth * SourceHeight;
        for (int y = 0; y < InnerHeight; y++)
        {
            int top = (frame / 5 * InnerHeight + y) * SourceHeight;
            int bottom = top + SourceHeight;
            int destY = row * TileHeight + BorderY + y;
            for (int x = 0; x < InnerWidth; x++)
            {
                int left = (frame % 5 * InnerWidth + x) * SourceWidth;
                int right = left + SourceWidth;
                long alpha = 0, luminance = 0;
                for (int sy = top / dy; sy * dy < bottom; sy++)
                {
                    int h = Math.Min(bottom, (sy + 1) * dy) - Math.Max(top, sy * dy);
                    for (int sx = left / dx; sx * dx < right; sx++)
                    {
                        int w = Math.Min(right, (sx + 1) * dx) - Math.Max(left, sx * dx);
                        int offset = 4 * (sy * SourceWidth + sx);
                        int weight = w * h * source[offset + 3];
                        alpha += weight;
                        luminance += (long)weight * source[offset];
                    }
                }
                int dest = 4 * (destY * Width + frame * TileWidth + BorderX + x);
                // These four RGBA sequences are grayscale. Filter with premultiplied
                // intensity, then restore straight alpha for URP's SrcAlpha blend.
                byte value = alpha == 0 ? source[0] : (byte)((luminance + alpha / 2) / alpha);
                atlas[dest] = atlas[dest + 1] = atlas[dest + 2] = value;
                atlas[dest + 3] = (byte)((alpha + area / 2) / area);
            }
        }
    }

    public static void Main(string[] args)
    {
        if (args.Length != 2)
            throw new ArgumentException("Expected a source RGBA directory and an output PNG path.");
        var atlas = new byte[Width * Height * 4];
        for (int row = 0; row < Names.Length; row++)
        {
            byte[] source = Read(Path.Combine(args[0], Names[row] + ".png"));
            // Keep transparent gutters light so minification does not add dark fringes.
            for (int i = row * Width * TileHeight * 4; i < (row + 1) * Width * TileHeight * 4; i += 4)
                atlas[i] = atlas[i + 1] = atlas[i + 2] = source[0];
            for (int frame = 0; frame < Frames; frame++)
                PackFrame(source, atlas, row, frame);
            // The last blend must sample frame zero of this row.
            for (int y = row * TileHeight; y < (row + 1) * TileHeight; y++)
                Buffer.BlockCopy(atlas, y * Width * 4, atlas,
                    (y * Width + Frames * TileWidth) * 4, TileWidth * 4);
        }
        using (var bitmap = new Bitmap(Width, Height, PixelFormat.Format32bppArgb))
        {
            var data = bitmap.LockBits(new Rectangle(0, 0, Width, Height),
                ImageLockMode.WriteOnly, PixelFormat.Format32bppArgb);
            try { Marshal.Copy(atlas, 0, data.Scan0, atlas.Length); }
            finally { bitmap.UnlockBits(data); }
            bitmap.Save(args[1], ImageFormat.Png);
        }
    }
}
