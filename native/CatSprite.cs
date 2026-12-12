using System;
using System.ComponentModel;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;

namespace BugPet
{
    // The native window and its per-pixel mask always come from the same bitmap.
    sealed class CatSprite : IDisposable
    {
        const int Side = 156;
        readonly MikanAnimation cat;
        readonly Bitmap image;
        internal Size Size { get { return image.Size; } }

        internal CatSprite(float scale = 1)
        {
            int pixels = (int)Math.Round(Side * scale);
            image = new Bitmap(pixels, pixels, PixelFormat.Format32bppPArgb);
            using (var stream = typeof(CatSprite).Assembly.GetManifestResourceStream("BugPet.mikan.png"))
            using (var artwork = Image.FromStream(stream))
                cat = new MikanAnimation(artwork);
        }

        internal void Start(int index,double now) { cat.Start(index,now); }

        internal void Show(IntPtr window, double seconds, double sinceGreeting, bool analyzing, bool hasIssue,bool dragging)
        {
            Draw(seconds, sinceGreeting, analyzing, hasIssue,dragging);
            Present(window, image);
        }

        internal Bitmap Draw(double seconds, double sinceGreeting, bool analyzing, bool hasIssue = false,bool dragging=false)
        {
            using (var canvas = Graphics.FromImage(image))
            {
                canvas.Clear(Color.Transparent);
                float scale = image.Width / (float)Side;
                canvas.ScaleTransform(scale, scale);
                canvas.SmoothingMode = SmoothingMode.AntiAlias;
                canvas.PixelOffsetMode = PixelOffsetMode.Half;
                canvas.InterpolationMode = InterpolationMode.HighQualityBilinear;
                cat.Draw(canvas, Side, seconds, sinceGreeting,analyzing || hasIssue || dragging);
                canvas.ScaleTransform(Side/128f,Side/128f);
                if (analyzing)
                {
                    double phase = seconds * Math.PI * 2 / 1.6;
                    Sparkle(canvas, 18, 22, 6, phase);
                    Sparkle(canvas, 108, 19, 8, phase + 2);
                    Sparkle(canvas, 116, 35, 4, phase + 4);
                }
                else if (hasIssue)
                {
                    using (var coral = new SolidBrush(Color.FromArgb(233, 78, 39)))
                    using (var white = new Pen(Color.White, 2.5f) { StartCap = LineCap.Round, EndCap = LineCap.Round })
                    {
                        canvas.FillEllipse(coral, 97, 9, 22, 22);
                        canvas.DrawEllipse(white, 97, 9, 22, 22);
                        canvas.DrawLine(white, 108, 14, 108, 21);
                        canvas.FillEllipse(Brushes.White, 106.5f, 24, 3, 3);
                    }
                }
            }
            return image;
        }

        static void Sparkle(Graphics canvas, float x, float y, float radius, double phase)
        {
            float r = radius * (float)(0.7 + 0.3 * Math.Cos(phase));
            float inset = r * 0.24f;
            var points = new[]
            {
                new PointF(x, y - r), new PointF(x + inset, y - inset),
                new PointF(x + r * 0.8f, y), new PointF(x + inset, y + inset),
                new PointF(x, y + r), new PointF(x - inset, y + inset),
                new PointF(x - r * 0.8f, y), new PointF(x - inset, y - inset),
            };
            using (var gold = new SolidBrush(Color.FromArgb(255, 215, 95)))
            using (var edge = new Pen(Color.FromArgb(180, 118, 40)) { LineJoin = LineJoin.Round })
            {
                canvas.FillPolygon(gold, points);
                canvas.DrawPolygon(edge, points);
            }
        }

        static void Present(IntPtr window, Bitmap bitmap)
        {
            var source = Point.Empty;
            var size = bitmap.Size;
            var blend = new BlendFunction { SourceConstantAlpha = 255, AlphaFormat = 1 };
            IntPtr dc = CreateCompatibleDC(IntPtr.Zero);
            if (dc == IntPtr.Zero) throw new Win32Exception();
            IntPtr texture = IntPtr.Zero;
            IntPtr previous = IntPtr.Zero;
            try
            {
                texture = bitmap.GetHbitmap(Color.FromArgb(0));
                previous = SelectObject(dc, texture);
                if (previous == IntPtr.Zero) throw new Win32Exception();
                const int ULW_ALPHA = 2;
                if (!UpdateLayeredWindow(window, IntPtr.Zero, IntPtr.Zero, ref size, dc,
                    ref source, 0, ref blend, ULW_ALPHA)) throw new Win32Exception();
            }
            finally
            {
                if (previous != IntPtr.Zero) SelectObject(dc, previous);
                if (texture != IntPtr.Zero) DeleteObject(texture);
                DeleteDC(dc);
            }
        }

        public void Dispose()
        {
            cat.Dispose();
            image.Dispose();
        }

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        struct BlendFunction
        {
            public byte BlendOp, BlendFlags, SourceConstantAlpha, AlphaFormat;
        }

        [DllImport("user32.dll", SetLastError = true)]
        static extern bool UpdateLayeredWindow(IntPtr window, IntPtr screen, IntPtr position,
            ref Size size, IntPtr sourceDC, ref Point source, int colorKey, ref BlendFunction blend, int flags);
        [DllImport("gdi32.dll", SetLastError = true)]
        static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll", SetLastError = true)]
        static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")]
        static extern bool DeleteObject(IntPtr obj);
        [DllImport("gdi32.dll")]
        static extern bool DeleteDC(IntPtr dc);
    }
}
