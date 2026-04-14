using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using OpenMacroBoard.SDK;

namespace StreamDeckHost.Rendering;

/// <summary>
/// Renders text labels, images, and composites onto 72×72 BGR24 bitmaps for Stream Deck keys.
/// Uses System.Drawing (Windows-only).
/// </summary>
internal static class TextRenderer
{
    private const int KeySize = 72;

    private static readonly Color Background     = Color.FromArgb(20, 30, 60);
    private static readonly Color Foreground     = Color.White;
    private static readonly Color GreyBackground = Color.FromArgb(35, 35, 35);
    private static readonly Color GreyForeground = Color.FromArgb(85, 85, 85);

    /// <summary>Text label centred on a dark background.</summary>
    public static KeyBitmap Render(string label)
    {
        using var bmp = new Bitmap(KeySize, KeySize, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(Background);
            using var font   = new Font("Segoe UI", 13f, FontStyle.Bold, GraphicsUnit.Point);
            using var brush  = new SolidBrush(Foreground);
            using var format = CentredFormat();
            g.DrawString(label, font, brush, ContentRect, format);
        }
        return ToBgr24(bmp);
    }

    /// <summary>Scale <paramref name="imageData"/> to fill the key face.</summary>
    public static KeyBitmap RenderImage(byte[] imageData)
    {
        using var ms  = new MemoryStream(imageData);
        using var src = Image.FromStream(ms);
        using var dst = new Bitmap(KeySize, KeySize, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(src, 0, 0, KeySize, KeySize);
        }
        return ToBgr24(dst);
    }

    /// <summary>
    /// Image scaled to fill the key face with <paramref name="label"/> in a translucent
    /// bar at the bottom (~20 px, semi-transparent dark background, white 9 pt text).
    /// </summary>
    public static KeyBitmap RenderComposed(byte[] imageData, string label)
    {
        using var ms  = new MemoryStream(imageData);
        using var src = Image.FromStream(ms);
        using var dst = new Bitmap(KeySize, KeySize, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;
            g.DrawImage(src, 0, 0, KeySize, KeySize);

            // Translucent dark bar at bottom.
            const int barHeight = 20;
            var barRect = new Rectangle(0, KeySize - barHeight, KeySize, barHeight);

            // Draw a semi-transparent overlay by blending: draw a dark rect at 70% opacity.
            using var overlay = new SolidBrush(Color.FromArgb(180, 0, 0, 0));
            g.FillRectangle(overlay, barRect);

            using var font   = new Font("Segoe UI", 9f, FontStyle.Regular, GraphicsUnit.Point);
            using var brush  = new SolidBrush(Color.White);
            using var format = CentredFormat();
            g.DrawString(label, font, brush,
                new RectangleF(1, KeySize - barHeight, KeySize - 2, barHeight - 1),
                format);
        }
        return ToBgr24(dst);
    }

    /// <summary>Dimmed text on dark grey background — for tombstoned (disconnected) clients.</summary>
    public static KeyBitmap RenderGrey(string? label)
    {
        using var bmp = new Bitmap(KeySize, KeySize, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(bmp))
        {
            g.Clear(GreyBackground);
            if (!string.IsNullOrEmpty(label))
            {
                using var font   = new Font("Segoe UI", 13f, FontStyle.Bold, GraphicsUnit.Point);
                using var brush  = new SolidBrush(GreyForeground);
                using var format = CentredFormat();
                g.DrawString(label, font, brush, ContentRect, format);
            }
        }
        return ToBgr24(bmp);
    }

    /// <summary>
    /// Grayscale + dimmed (40 % brightness) version of an image — for tombstoned buttons
    /// that had an icon.
    /// </summary>
    public static KeyBitmap RenderImageGrey(byte[] imageData)
    {
        using var ms  = new MemoryStream(imageData);
        using var src = Image.FromStream(ms);
        using var dst = new Bitmap(KeySize, KeySize, PixelFormat.Format24bppRgb);
        using (var g = Graphics.FromImage(dst))
        {
            g.InterpolationMode = InterpolationMode.HighQualityBicubic;

            // Grayscale + 40 % brightness via a ColorMatrix.
            float s = 0.40f; // brightness scale
            var cm = new System.Drawing.Imaging.ColorMatrix(new[]
            {
                new[] { 0.299f * s, 0.299f * s, 0.299f * s, 0f, 0f },
                new[] { 0.587f * s, 0.587f * s, 0.587f * s, 0f, 0f },
                new[] { 0.114f * s, 0.114f * s, 0.114f * s, 0f, 0f },
                new[] { 0f,         0f,          0f,         1f, 0f },
                new[] { 0f,         0f,          0f,         0f, 1f },
            });

            using var ia = new ImageAttributes();
            ia.SetColorMatrix(cm, ColorMatrixFlag.Default, ColorAdjustType.Bitmap);

            g.DrawImage(src,
                new Rectangle(0, 0, KeySize, KeySize),
                0, 0, src.Width, src.Height,
                GraphicsUnit.Pixel, ia);
        }
        return ToBgr24(dst);
    }

    /// <summary>Solid black — clears a released slot.</summary>
    public static KeyBitmap RenderBlank() =>
        KeyBitmap.Create.FromBgr24Array(KeySize, KeySize, new byte[KeySize * KeySize * 3]);

    // ── Helpers ───────────────────────────────────────────────────────────────

    private static readonly RectangleF ContentRect = new(2, 2, KeySize - 4, KeySize - 4);

    private static StringFormat CentredFormat() => new()
    {
        Alignment     = StringAlignment.Center,
        LineAlignment = StringAlignment.Center,
        Trimming      = StringTrimming.EllipsisCharacter,
    };

    private static KeyBitmap ToBgr24(Bitmap bmp)
    {
        var rect     = new Rectangle(0, 0, KeySize, KeySize);
        var data     = bmp.LockBits(rect, ImageLockMode.ReadOnly, PixelFormat.Format24bppRgb);
        try
        {
            int rowBytes = KeySize * 3;
            var pixels   = new byte[KeySize * rowBytes];
            for (int y = 0; y < KeySize; y++)
            {
                IntPtr src = data.Scan0 + y * data.Stride;
                Marshal.Copy(src, pixels, y * rowBytes, rowBytes);
            }
            return KeyBitmap.Create.FromBgr24Array(KeySize, KeySize, pixels);
        }
        finally { bmp.UnlockBits(data); }
    }
}
