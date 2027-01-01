using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Globalization;

namespace MemoryOrb
{
    internal static class UiUtil
    {
        private static float? _dpiScale;

        /// <summary>System DPI scale (1.0 at 96 DPI). The manifest declares system DPI awareness.</summary>
        public static float DpiScale
        {
            get
            {
                if (!_dpiScale.HasValue)
                {
                    float value = 1f;
                    try
                    {
                        using (Graphics g = Graphics.FromHwnd(IntPtr.Zero))
                            value = g.DpiX / 96f;
                    }
                    catch
                    {
                        value = 1f;
                    }
                    if (value < 1f) value = 1f;
                    _dpiScale = value;
                }
                return _dpiScale.Value;
            }
        }

        public static Font Font(float pixelSize, FontStyle style)
        {
            try
            {
                return new Font("Microsoft YaHei UI", pixelSize, style, GraphicsUnit.Pixel);
            }
            catch
            {
                return new Font(SystemFonts.MessageBoxFont.FontFamily, pixelSize, style, GraphicsUnit.Pixel);
            }
        }

        public static Color WithAlpha(Color color, int alpha)
        {
            if (alpha < 0) alpha = 0;
            if (alpha > 255) alpha = 255;
            return Color.FromArgb(alpha, color.R, color.G, color.B);
        }

        public static Color Mix(Color a, Color b, float t)
        {
            if (t < 0f) t = 0f;
            if (t > 1f) t = 1f;
            return Color.FromArgb(
                (int)Math.Round(a.A + (b.A - a.A) * t),
                (int)Math.Round(a.R + (b.R - a.R) * t),
                (int)Math.Round(a.G + (b.G - a.G) * t),
                (int)Math.Round(a.B + (b.B - a.B) * t));
        }

        public static Color Darken(Color color, float factor)
        {
            return Color.FromArgb(color.A,
                (int)Math.Round(color.R * factor),
                (int)Math.Round(color.G * factor),
                (int)Math.Round(color.B * factor));
        }

        public static GraphicsPath RoundedRect(RectangleF rect, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float max = Math.Min(rect.Width, rect.Height) / 2f;
            if (radius > max) radius = max;
            if (radius <= 0.1f)
            {
                path.AddRectangle(rect);
                return path;
            }
            float d = radius * 2f;
            path.AddArc(rect.X, rect.Y, d, d, 180f, 90f);
            path.AddArc(rect.Right - d, rect.Y, d, d, 270f, 90f);
            path.AddArc(rect.Right - d, rect.Bottom - d, d, d, 0f, 90f);
            path.AddArc(rect.X, rect.Bottom - d, d, d, 90f, 90f);
            path.CloseFigure();
            return path;
        }

        public static void FillRoundedRect(Graphics g, Color color, RectangleF rect, float radius)
        {
            using (GraphicsPath path = RoundedRect(rect, radius))
            using (SolidBrush brush = new SolidBrush(color))
                g.FillPath(brush, path);
        }

        public static void DrawRoundedRect(Graphics g, Color color, RectangleF rect, float radius, float width)
        {
            using (GraphicsPath path = RoundedRect(rect, radius))
            using (Pen pen = new Pen(color, width))
                g.DrawPath(pen, path);
        }

        public static string FormatBytes(long bytes)
        {
            if (bytes < 0) bytes = 0;
            if (bytes < 1024L) return bytes.ToString(CultureInfo.InvariantCulture) + " B";
            double kb = bytes / 1024.0;
            if (kb < 1024.0) return kb.ToString("0", CultureInfo.InvariantCulture) + " KB";
            double mb = kb / 1024.0;
            if (mb < 1024.0) return mb.ToString("0.0", CultureInfo.InvariantCulture) + " MB";
            double gb = mb / 1024.0;
            return gb.ToString("0.00", CultureInfo.InvariantCulture) + " GB";
        }

        public static string FormatGb(ulong bytes)
        {
            double gb = bytes / (1024.0 * 1024.0 * 1024.0);
            return gb.ToString("0.0", CultureInfo.InvariantCulture);
        }
    }
}
