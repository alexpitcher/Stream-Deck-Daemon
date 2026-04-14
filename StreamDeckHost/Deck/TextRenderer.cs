using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OpenMacroBoard.SDK;

namespace StreamDeckHost.Deck;

/// <summary>
/// Renders text labels or raw image data onto a square bitmap for Stream Deck keys.
/// Uses System.Drawing, then hands raw BGR24 bytes to the OpenMacroBoard factory.
/// </summary>
internal static class TextRenderer
{
    private static readonly Color Background     = Color.FromArgb(20, 30, 60);
    private static readonly Color Foreground     = Color.White;
    private static readonly Color GreyBackground = Color.FromArgb(35, 35, 35);
    private static readonly Color GreyForeground = Color.FromArgb(85, 85, 85);

    /// <summary>
    /// Produce a <see cref="KeyBitmap"/> containing <paramref name="label"/> centred
    /// on a dark background.
    /// </summary>
    /// <param name="label">Text to display (keep short — one or two words).</param>
    /// <param name="keySize">Pixel size of the key face (Stream Deck MK.2 = 72).</param>
    public static KeyBitmap Render(string label, int keySize = 72)
    {
        // Render into a 24bpp BGR bitmap (Format24bppRgb stores bytes as B,G,R on Windows,
        // which matches the BGR24 layout expected by FromBgr24Array).
        using var bmp = new Bitmap(keySize, keySize, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Background);

            using var font   = new Font("Segoe UI", 13f, FontStyle.Bold, GraphicsUnit.Point);
            using var brush  = new SolidBrush(Foreground);
            using var format = new StringFormat
            {
                Alignment     = StringAlignment.Center,
                LineAlignment = StringAlignment.Center,
                Trimming      = StringTrimming.EllipsisCharacter,
            };

            g.DrawString(label, font, brush, new RectangleF(2, 2, keySize - 4, keySize - 4), format);
        }

        return ToBgr24KeyBitmap(bmp, keySize);
    }

    /// <summary>
    /// Decode <paramref name="imageData"/> (PNG, JPEG, BMP, etc.) and scale it to fit
    /// the key face, producing a <see cref="KeyBitmap"/>.
    /// </summary>
    /// <param name="imageData">Raw image bytes in any format System.Drawing can load.</param>
    /// <param name="keySize">Pixel size of the key face (Stream Deck MK.2 = 72).</param>
    public static KeyBitmap RenderImage(byte[] imageData, int keySize = 72)
    {
        using var ms  = new MemoryStream(imageData);
        using var src = Image.FromStream(ms);
        using var dst = new Bitmap(keySize, keySize, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(src, 0, 0, keySize, keySize);
        }

        return ToBgr24KeyBitmap(dst, keySize);
    }

    /// <summary>Dimmed version of <paramref name="label"/> on a dark grey background — used for greyed-out buttons.</summary>
    public static KeyBitmap RenderGrey(string? label, int keySize = 72)
    {
        using var bmp = new Bitmap(keySize, keySize, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(GreyBackground);
            if (!string.IsNullOrEmpty(label))
            {
                using var font   = new Font("Segoe UI", 13f, FontStyle.Bold, GraphicsUnit.Point);
                using var brush  = new SolidBrush(GreyForeground);
                using var format = new StringFormat
                {
                    Alignment     = StringAlignment.Center,
                    LineAlignment = StringAlignment.Center,
                    Trimming      = StringTrimming.EllipsisCharacter,
                };
                g.DrawString(label, font, brush, new RectangleF(2, 2, keySize - 4, keySize - 4), format);
            }
        }
        return ToBgr24KeyBitmap(bmp, keySize);
    }

    /// <summary>Solid black key — used to clear a released button slot.</summary>
    public static KeyBitmap RenderBlank(int keySize = 72) =>
        KeyBitmap.Create.FromBgr24Array(keySize, keySize, new byte[keySize * keySize * 3]);

    // Shared pixel-extraction helper.
    private static KeyBitmap ToBgr24KeyBitmap(Bitmap bmp, int keySize)
    {
        var rect     = new Rectangle(0, 0, keySize, keySize);
        var data     = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            int rowBytes = keySize * 3;
            var pixels   = new byte[keySize * rowBytes];
            for (int y = 0; y < keySize; y++)
            {
                IntPtr src = data.Scan0 + y * data.Stride;
                Marshal.Copy(src, pixels, y * rowBytes, rowBytes);
            }
            return KeyBitmap.Create.FromBgr24Array(keySize, keySize, pixels);
        }
        finally { bmp.UnlockBits(data); }
    }
}
