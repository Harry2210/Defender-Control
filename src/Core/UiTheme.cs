using System;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.IO;
using System.Reflection;

namespace DefenderControlRebuild.Core
{
    public static class UiTheme
    {
        private static Icon _cachedAppIcon;

        private static string BinDir
        {
            get
            {
                try
                {
                    string loc = Assembly.GetExecutingAssembly().Location;
                    if (!string.IsNullOrEmpty(loc))
                        return Path.GetDirectoryName(loc);
                }
                catch { }
                return null;
            }
        }

        private static Bitmap LoadPngFile(string fileName)
        {
            // Try external file first (development / override)
            string dir = BinDir;
            if (dir != null)
            {
                string path = Path.Combine(dir, fileName);
                if (File.Exists(path))
                {
                    try { return (Bitmap)Image.FromFile(path); }
                    catch { }
                }
            }
            // Fall back to embedded resource (portable single-EXE mode)
            try
            {
                Stream stream = Assembly.GetExecutingAssembly().GetManifestResourceStream(fileName);
                if (stream != null)
                    return (Bitmap)Image.FromStream(stream);
            }
            catch { }
            return null;
        }
        public static readonly Color RunningColor = Color.FromArgb(16, 124, 16);
        public static readonly Color OffColor = Color.FromArgb(196, 43, 28);
        public static readonly Color WarningColor = Color.FromArgb(157, 93, 0);
        public static readonly Color UnknownColor = Color.FromArgb(96, 96, 96);

        public static Color ColorFor(DefenderState state)
        {
            switch (state)
            {
                case DefenderState.Running: return RunningColor;
                case DefenderState.TurnedOff: return OffColor;
                case DefenderState.CannotStart: return WarningColor;
                default: return UnknownColor;
            }
        }

        public static Bitmap CreateShieldBitmap(int size, DefenderState state)
        {
            if (size < 8) size = 8;

            // For ON / OFF states use the user-supplied PNGs, resized with high quality.
            string pngName = null;
            if (state == DefenderState.Running)   pngName = "icon_on.png";
            if (state == DefenderState.TurnedOff) pngName = "icon_off.png";

            if (pngName != null)
            {
                Bitmap src = LoadPngFile(pngName);
                if (src != null)
                {
                    Bitmap dst = new Bitmap(size, size, PixelFormat.Format32bppArgb);
                    using (Graphics g = Graphics.FromImage(dst))
                    {
                        g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                        g.SmoothingMode = SmoothingMode.AntiAlias;
                        g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                        g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
                        g.Clear(Color.Transparent);
                        g.DrawImage(src, 0, 0, size, size);
                    }
                    src.Dispose();
                    return dst;
                }
            }

            // Fallback: GDI+ drawn shield for CannotStart / Unknown.
            return CreateShieldBitmapGdi(size, state);
        }

        private static Bitmap CreateShieldBitmapGdi(int size, DefenderState state)
        {
            Color color = ColorFor(state);
            Bitmap bmp = new Bitmap(size, size, PixelFormat.Format32bppArgb);

            using (Graphics g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);

                float w = size;
                float h = size;
                using (GraphicsPath path = BuildShieldPath(w, h))
                {
                    Color light = Lighten(color, 0.28f);
                    Color dark = Darken(color, 0.18f);
                    using (LinearGradientBrush brush = new LinearGradientBrush(
                        new RectangleF(0, 0, w, h), light, dark, 90f))
                    using (Pen outline = new Pen(Color.White, Math.Max(1.4f, w * 0.035f)))
                    {
                        g.FillPath(brush, path);
                        g.DrawPath(outline, path);
                    }
                }

                DrawSymbol(g, state, w, h);
            }
            return bmp;
        }

        private static GraphicsPath BuildShieldPath(float w, float h)
        {
            GraphicsPath path = new GraphicsPath();
            float left = w * 0.12f;
            float right = w * 0.88f;
            float top = h * 0.08f;
            float mid = h * 0.47f;
            float bottom = h * 0.92f;

            path.AddLine(left, top, right, top);
            path.AddLine(right, top, right, mid);
            path.AddBezier(right, mid, right, h * 0.70f, w * 0.66f, h * 0.84f, w * 0.50f, bottom);
            path.AddBezier(w * 0.50f, bottom, w * 0.34f, h * 0.84f, left, h * 0.70f, left, mid);
            path.CloseFigure();
            return path;
        }

        private static void DrawSymbol(Graphics g, DefenderState state, float w, float h)
        {
            float penWidth = Math.Max(1.8f, w * 0.09f);
            using (Pen pen = new Pen(Color.White, penWidth))
            {
                pen.StartCap = LineCap.Round;
                pen.EndCap = LineCap.Round;
                pen.LineJoin = LineJoin.Round;

                switch (state)
                {
                    case DefenderState.Running:
                        g.DrawLines(pen, new[]
                        {
                            new PointF(w * 0.28f, h * 0.52f),
                            new PointF(w * 0.44f, h * 0.68f),
                            new PointF(w * 0.72f, h * 0.34f)
                        });
                        break;

                    case DefenderState.TurnedOff:
                        g.DrawLine(pen, w * 0.33f, h * 0.35f, w * 0.67f, h * 0.69f);
                        g.DrawLine(pen, w * 0.67f, h * 0.35f, w * 0.33f, h * 0.69f);
                        break;

                    case DefenderState.CannotStart:
                        g.DrawLine(pen, w * 0.50f, h * 0.28f, w * 0.50f, h * 0.56f);
                        using (SolidBrush b = new SolidBrush(Color.White))
                            g.FillEllipse(b, w * 0.45f, h * 0.66f, w * 0.10f, h * 0.10f);
                        break;

                    default:
                        using (Font font = new Font("Segoe UI", w * 0.40f, FontStyle.Bold, GraphicsUnit.Pixel))
                        using (StringFormat sf = new StringFormat())
                        using (SolidBrush b = new SolidBrush(Color.White))
                        {
                            sf.Alignment = StringAlignment.Center;
                            sf.LineAlignment = StringAlignment.Center;
                            g.DrawString("?", font, b, new RectangleF(0, h * 0.14f, w, h * 0.62f), sf);
                        }
                        break;
                }
            }
        }

        public static Icon CreateIcon(int size, DefenderState state)
        {
            using (Bitmap bmp = CreateShieldBitmap(size, state))
            {
                IntPtr hIcon = bmp.GetHicon();
                try
                {
                    using (Icon temp = Icon.FromHandle(hIcon))
                        return (Icon)temp.Clone();
                }
                finally
                {
                    NativeMethods.DestroyIcon(hIcon);
                }
            }
        }

        public static Icon CreateAppIcon()
        {
            if (_cachedAppIcon == null)
            {
                // Prefer the icon embedded in the EXE. Windows uses this native
                // icon handle for a directly-running taskbar button; the build
                // script derives it from app.png, so it remains the single source.
                try
                {
                    string exePath = Assembly.GetExecutingAssembly().Location;
                    if (!string.IsNullOrEmpty(exePath) && File.Exists(exePath))
                        _cachedAppIcon = Icon.ExtractAssociatedIcon(exePath);
                }
                catch { }
            }

            if (_cachedAppIcon == null)
            {
                Bitmap src = LoadPngFile("app.png");
                if (src != null)
                {
                    try
                    {
                        using (Bitmap dst = new Bitmap(32, 32, PixelFormat.Format32bppArgb))
                        {
                            using (Graphics g = Graphics.FromImage(dst))
                            {
                                g.InterpolationMode = InterpolationMode.HighQualityBicubic;
                                g.SmoothingMode = SmoothingMode.AntiAlias;
                                g.PixelOffsetMode = System.Drawing.Drawing2D.PixelOffsetMode.HighQuality;
                                g.CompositingQuality = System.Drawing.Drawing2D.CompositingQuality.HighQuality;
                                g.Clear(Color.Transparent);
                                g.DrawImage(src, 0, 0, 32, 32);
                            }
                            IntPtr hIcon = dst.GetHicon();
                            try
                            {
                                using (Icon temp = Icon.FromHandle(hIcon))
                                    _cachedAppIcon = (Icon)temp.Clone();
                            }
                            finally
                            {
                                NativeMethods.DestroyIcon(hIcon);
                            }
                        }
                    }
                    finally
                    {
                        src.Dispose();
                    }
                }
            }

            if (_cachedAppIcon != null)
                return (Icon)_cachedAppIcon.Clone();

            return CreateIcon(32, DefenderState.Running);
        }

        private static Color Lighten(Color c, float amount)
        {
            return Color.FromArgb(c.A,
                Clamp(c.R + (255 - c.R) * amount),
                Clamp(c.G + (255 - c.G) * amount),
                Clamp(c.B + (255 - c.B) * amount));
        }

        private static Color Darken(Color c, float amount)
        {
            return Color.FromArgb(c.A,
                Clamp(c.R * (1f - amount)),
                Clamp(c.G * (1f - amount)),
                Clamp(c.B * (1f - amount)));
        }

        private static int Clamp(float v)
        {
            if (v < 0) return 0;
            if (v > 255) return 255;
            return (int)Math.Round(v);
        }
    }
}
