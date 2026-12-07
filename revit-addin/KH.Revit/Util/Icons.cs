using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace KH.Revit.Util
{
    /// <summary>
    /// Draws simple ribbon icons (a coloured tile with a short label) so the
    /// add-in ships without image files. Replace with real PNGs any time.
    /// </summary>
    public static class Icons
    {
        public static readonly Color Blue = Color.FromRgb(0x1F, 0x4E, 0x78);
        public static readonly Color Green = Color.FromRgb(0x2E, 0x7D, 0x32);
        public static readonly Color Orange = Color.FromRgb(0xE6, 0x7E, 0x22);
        public static readonly Color Purple = Color.FromRgb(0x6A, 0x1B, 0x9A);
        public static readonly Color Red = Color.FromRgb(0xC6, 0x28, 0x28);
        public static readonly Color Teal = Color.FromRgb(0x00, 0x79, 0x6B);

        public static BitmapSource Tile(string text, Color color, int size)
        {
            var visual = new DrawingVisual();
            using (var dc = visual.RenderOpen())
            {
                var radius = size / 6.0;
                dc.DrawRoundedRectangle(new SolidColorBrush(color), null, new Rect(0, 0, size, size), radius, radius);
                var ft = new FormattedText(
                    text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
                    new Typeface(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Normal),
                    size * (text.Length > 2 ? 0.34 : 0.46), Brushes.White, 1.0);
                dc.DrawText(ft, new Point((size - ft.Width) / 2, (size - ft.Height) / 2));
            }
            var bmp = new RenderTargetBitmap(size, size, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(visual);
            bmp.Freeze();
            return bmp;
        }

        public static Color Named(string name)
        {
            switch ((name ?? "").ToLowerInvariant())
            {
                case "green": return Green;
                case "orange": return Orange;
                case "purple": return Purple;
                case "red": return Red;
                case "teal": return Teal;
                default: return Blue;
            }
        }
    }
}
