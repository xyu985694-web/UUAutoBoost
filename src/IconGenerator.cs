using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Text;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace UUAutoBoost
{
    public static class IconGenerator
    {
        [DllImport("user32.dll", CharSet = CharSet.Auto)]
        private static extern bool DestroyIcon(IntPtr handle);

        public static Icon CreateTrayIcon(bool activeBoost)
        {
            using (Bitmap bmp = RenderLogoBitmap(64, activeBoost))
            {
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                    {
                        return (Icon)temp.Clone();
                    }
                }
                finally
                {
                    DestroyIcon(hIcon);
                }
            }
        }

        private static ImageSource _cachedWindowIcon;

        public static ImageSource CreateWindowIconSource()
        {
            if (_cachedWindowIcon != null)
            {
                return _cachedWindowIcon;
            }
            using (Bitmap bmp = RenderLogoBitmap(128, true))
            {
                using (MemoryStream ms = new MemoryStream())
                {
                    bmp.Save(ms, System.Drawing.Imaging.ImageFormat.Png);
                    ms.Position = 0;
                    BitmapImage img = new BitmapImage();
                    img.BeginInit();
                    img.CacheOption = BitmapCacheOption.OnLoad;
                    img.StreamSource = ms;
                    img.EndInit();
                    img.Freeze();
                    _cachedWindowIcon = img;
                    return img;
                }
            }
        }

        private static Bitmap RenderLogoBitmap(int size, bool active)
        {
            Bitmap bmp = new Bitmap(size, size);
            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                g.PixelOffsetMode = PixelOffsetMode.HighQuality;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(System.Drawing.Color.Transparent);

                float pad = size * 0.06f;
                float rectSize = size - pad * 2f;
                float radius = size * 0.24f;

                using (GraphicsPath path = CreateRoundedRect(pad, pad, rectSize, rectSize, radius))
                {
                    System.Drawing.Color c1 = System.Drawing.Color.FromArgb(255, 29, 33, 68);
                    System.Drawing.Color c2 = System.Drawing.Color.FromArgb(255, 18, 20, 42);
                    using (System.Drawing.Drawing2D.LinearGradientBrush bg = new System.Drawing.Drawing2D.LinearGradientBrush(
                        new RectangleF(0, 0, size, size), c1, c2, LinearGradientMode.ForwardDiagonal))
                    {
                        g.FillPath(bg, path);
                    }

                    System.Drawing.Color borderColor = active
                        ? System.Drawing.Color.FromArgb(230, 0, 220, 170)
                        : System.Drawing.Color.FromArgb(160, 90, 102, 160);
                    using (System.Drawing.Pen pen = new System.Drawing.Pen(borderColor, Math.Max(1.5f, size * 0.045f)))
                    {
                        g.DrawPath(pen, path);
                    }
                }

                // Lightning bolt emblem in UU mint cyan
                PointF[] bolt = new PointF[]
                {
                    new PointF(size * 0.56f, size * 0.17f),
                    new PointF(size * 0.28f, size * 0.53f),
                    new PointF(size * 0.47f, size * 0.53f),
                    new PointF(size * 0.41f, size * 0.83f),
                    new PointF(size * 0.72f, size * 0.45f),
                    new PointF(size * 0.53f, size * 0.45f)
                };

                System.Drawing.Color accentTop = active
                    ? System.Drawing.Color.FromArgb(255, 36, 245, 195)
                    : System.Drawing.Color.FromArgb(255, 155, 165, 210);
                System.Drawing.Color accentBottom = active
                    ? System.Drawing.Color.FromArgb(255, 0, 195, 150)
                    : System.Drawing.Color.FromArgb(255, 110, 120, 165);

                using (System.Drawing.Drawing2D.LinearGradientBrush boltBrush = new System.Drawing.Drawing2D.LinearGradientBrush(
                    new RectangleF(0, 0, size, size), accentTop, accentBottom, LinearGradientMode.Vertical))
                {
                    g.FillPolygon(boltBrush, bolt);
                }
            }
            return bmp;
        }

        private static GraphicsPath CreateRoundedRect(float x, float y, float width, float height, float radius)
        {
            GraphicsPath path = new GraphicsPath();
            float d = radius * 2f;
            path.AddArc(x, y, d, d, 180, 90);
            path.AddArc(x + width - d, y, d, d, 270, 90);
            path.AddArc(x + width - d, y + height - d, d, d, 0, 90);
            path.AddArc(x, y + height - d, d, d, 90, 90);
            path.CloseFigure();
            return path;
        }
    }
}
