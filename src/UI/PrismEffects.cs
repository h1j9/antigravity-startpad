using System;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;

namespace AntigravityStartpad.UI
{
    /// <summary>
    /// Generates Obsidian Prism-inspired optical effects natively in WPF:
    /// 1) Pre-rendered frozen 360-degree Gemini 4-color conic gradient texture rotated smoothly on GPU.
    /// 2) Subtle dot-matrix starlight brush for the lower atmospheric nebula glow.
    /// Zero external dependencies, negligible memory, and auto-pausable when hidden to tray.
    /// </summary>
    internal static class PrismEffects
    {
        private static BitmapSource _cachedConicBitmap;

        private struct AngleStop
        {
            public double Deg;
            public byte A;
            public byte R;
            public byte G;
            public byte B;

            public AngleStop(double deg, byte a, byte r, byte g, byte b)
            {
                Deg = deg;
                A = a;
                R = r;
                G = g;
                B = b;
            }
        }

        // Dual opposing Gemini 4-color light beams separated by dark translucent obsidian glass,
        // matching Obsidian Prism's composer rim aesthetics (#4285F4 / #9B72CB / #EA4335 / #FBBC04 / #34A853).
        private static readonly AngleStop[] GeminiRimStops = new AngleStop[]
        {
            new AngleStop(0,   44, 0xDA, 0xE4, 0xFF), // Subtle obsidian glass gap
            new AngleStop(18,  90, 0x42, 0x85, 0xF4), // Lead-in Cobalt Blue
            new AngleStop(40, 245, 0x42, 0x85, 0xF4), // Vivid Cobalt Blue
            new AngleStop(68, 250, 0x9B, 0x72, 0xCB), // Iris Purple
            new AngleStop(96, 250, 0xEA, 0x43, 0x35), // Coral Red
            new AngleStop(122, 245, 0xFB, 0xBC, 0x04), // Warm Gold
            new AngleStop(144, 225, 0x34, 0xA8, 0x53), // Emerald Green
            new AngleStop(162, 54, 0xDA, 0xE4, 0xFF), // Fade back to dark glass
            new AngleStop(180, 44, 0xDA, 0xE4, 0xFF), // Opposite glass gap
            new AngleStop(198, 95, 0x34, 0xA8, 0x53), // Opposing Emerald lead-in
            new AngleStop(220, 240, 0x42, 0x85, 0xF4), // Cobalt Blue
            new AngleStop(250, 248, 0x9B, 0x72, 0xCB), // Iris Purple
            new AngleStop(282, 248, 0xEA, 0x43, 0x35), // Coral Red
            new AngleStop(312, 245, 0xFB, 0xBC, 0x04), // Warm Gold
            new AngleStop(338, 175, 0x7C, 0xE2, 0xFF), // Cool prism specular tail
            new AngleStop(360, 44, 0xDA, 0xE4, 0xFF)
        };

        public static BitmapSource GetGeminiConicBitmap()
        {
            if (_cachedConicBitmap != null)
            {
                return _cachedConicBitmap;
            }

            const int size = 256;
            const double half = (size - 1) * 0.5;
            byte[] pixels = new byte[size * size * 4];

            for (int y = 0; y < size; y++)
            {
                double dy = y - half;
                int rowOffset = y * size * 4;
                for (int x = 0; x < size; x++)
                {
                    double dx = x - half;
                    double deg = Math.Atan2(dy, dx) * (180.0 / Math.PI);
                    if (deg < 0) deg += 360.0;

                    byte a, r, g, b;
                    SampleStops(deg, out a, out r, out g, out b);

                    // Pbgra32 requires premultiplied RGB
                    double alpha = a / 255.0;
                    int idx = rowOffset + x * 4;
                    pixels[idx + 0] = (byte)(b * alpha);
                    pixels[idx + 1] = (byte)(g * alpha);
                    pixels[idx + 2] = (byte)(r * alpha);
                    pixels[idx + 3] = a;
                }
            }

            var bmp = BitmapSource.Create(size, size, 96, 96, PixelFormats.Pbgra32, null, pixels, size * 4);
            bmp.Freeze();
            _cachedConicBitmap = bmp;
            return bmp;
        }

        private static void SampleStops(double deg, out byte a, out byte r, out byte g, out byte b)
        {
            AngleStop[] stops = GeminiRimStops;
            for (int i = 0; i < stops.Length - 1; i++)
            {
                if (deg >= stops[i].Deg && deg <= stops[i + 1].Deg)
                {
                    double span = stops[i + 1].Deg - stops[i].Deg;
                    double t = span > 0 ? (deg - stops[i].Deg) / span : 0.0;
                    // Smoothstep easing for silky optical gradient transitions
                    t = t * t * (3.0 - 2.0 * t);
                    a = LerpByte(stops[i].A, stops[i + 1].A, t);
                    r = LerpByte(stops[i].R, stops[i + 1].R, t);
                    g = LerpByte(stops[i].G, stops[i + 1].G, t);
                    b = LerpByte(stops[i].B, stops[i + 1].B, t);
                    return;
                }
            }
            AngleStop last = stops[stops.Length - 1];
            a = last.A; r = last.R; g = last.G; b = last.B;
        }

        private static byte LerpByte(byte c0, byte c1, double t)
        {
            int v = (int)Math.Round(c0 + (c1 - c0) * t);
            if (v < 0) return 0;
            if (v > 255) return 255;
            return (byte)v;
        }

        public static ImageBrush CreateRotatingGeminiBrush(double initialAngle, out RotateTransform rotateTransform)
        {
            rotateTransform = new RotateTransform(initialAngle, 0.5, 0.5);
            var group = new TransformGroup();
            // Slight scale-up ensures rotated square texture covers rectangular corners seamlessly
            group.Children.Add(new ScaleTransform(1.42, 1.42, 0.5, 0.5));
            group.Children.Add(rotateTransform);

            var brush = new ImageBrush(GetGeminiConicBitmap())
            {
                Stretch = Stretch.Fill,
                RelativeTransform = group
            };
            RenderOptions.SetBitmapScalingMode(brush, BitmapScalingMode.Linear);
            return brush;
        }

        public static DrawingBrush CreateSubtleDotMatrixBrush()
        {
            var group = new DrawingGroup();
            // Explicit 12x12 tile bounds so WPF doesn't stretch the single dot to fill the tile!
            group.Children.Add(new GeometryDrawing(Brushes.Transparent, null, new RectangleGeometry(new Rect(0, 0, 12, 12))));
            var dotBrush = new SolidColorBrush(Color.FromArgb(62, 0xD6, 0xE2, 0xFF));
            dotBrush.Freeze();
            var geom = new EllipseGeometry(new Point(6, 6), 0.75, 0.75);
            geom.Freeze();
            group.Children.Add(new GeometryDrawing(dotBrush, null, geom));
            group.Freeze();

            var brush = new DrawingBrush(group)
            {
                TileMode = TileMode.Tile,
                Viewport = new Rect(0, 0, 12, 12),
                ViewportUnits = BrushMappingMode.Absolute
            };
            brush.Freeze();
            return brush;
        }

        public static DoubleAnimation CreateOrbitAnimation(double durationSeconds)
        {
            return new DoubleAnimation(0, 360, new Duration(TimeSpan.FromSeconds(durationSeconds)))
            {
                RepeatBehavior = RepeatBehavior.Forever
            };
        }
    }
}
