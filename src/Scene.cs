using System.Globalization;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FrameBridge;

internal static class Scene
{
    // Fixed geometry and a moving sample marker make runs repeatable at any DPI.
    public static byte[] Generate(int tick)
    {
        var data = new byte[Frame.Bytes];
        Generate(tick, data);
        return data;
    }

    public static void Generate(int tick, byte[] data)
    {
        var visual = new DrawingVisual();
        using (var d = visual.RenderOpen())
        {
            if (Frame.W != 768) d.PushTransform(new ScaleTransform(Frame.W / 768d, Frame.H / 432d));
            d.DrawRectangle(new SolidColorBrush(Color.FromRgb(9, 23, 37)), null, new Rect(0, 0, 768, 432));
            var grid = new Pen(new SolidColorBrush(Color.FromRgb(28, 51, 69)), 1);
            for (int i = 0; i < 768; i += 32) d.DrawLine(grid, new Point(i, 0), new Point(i, 432));
            for (int i = 0; i < 432; i += 32) d.DrawLine(grid, new Point(0, i), new Point(768, i));
            DrawLabel(d, "SIGNAL    /    02", 34, 30, 22, Brushes.Aquamarine);
            DrawLabel(d, "SYNTHETIC   •   " + Frame.Size, 460, 34, 18, Brushes.LightSteelBlue);
            DrawLabel(d, "00     01     02     03     04     05     06     07     08", 34, 382, 20, Brushes.LightSteelBlue);
            double Y(int x) => 218 + Math.Sin(x / 48d) * 63 + Math.Cos(x / 17d) * 25;
            var line = new Pen(Brushes.Aquamarine, 4);
            var other = new Pen(Brushes.CornflowerBlue, 2);
            for (int x = 33; x < 736; x++)
            {
                d.DrawLine(line, new Point(x - 1, Y(x - 1)), new Point(x, Y(x)));
                d.DrawLine(other, new Point(x - 1, 242 + Math.Sin((x - 1) / 26d) * 49), new Point(x, 242 + Math.Sin(x / 26d) * 49));
            }
            int sample = 42 + (tick * 9 % 668);
            d.DrawLine(new Pen(Brushes.White, 2), new Point(sample, 91), new Point(sample, 357));
            d.DrawEllipse(Brushes.Aquamarine, new Pen(Brushes.White, 4), new Point(sample, Y(sample)), 11, 11);
            DrawLabel(d, $"#{tick:0000}", 40, 82, 26, Brushes.White);
            if (Frame.W != 768) d.Pop();
        }
        var target = new RenderTargetBitmap(Frame.W, Frame.H, 96, 96, PixelFormats.Pbgra32);
        target.Render(visual);
        target.CopyPixels(data, Frame.Stride, 0);
    }

    private static void DrawLabel(DrawingContext d, string s, double x, double y, int size, Brush brush) =>
        d.DrawText(new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight,
            new Typeface("Consolas"), size, brush, 1), new Point(x, y));

    public static BitmapSource Mark(byte[] input, Tile[] regions)
    {
        var visual = new DrawingVisual();
        using (var d = visual.RenderOpen())
        {
            d.DrawImage(BitmapSource.Create(Frame.W, Frame.H, 96, 96, PixelFormats.Bgr32, null, input, Frame.Stride), new Rect(0, 0, Frame.W, Frame.H));
            var shade = new SolidColorBrush(Color.FromArgb(45, 255, 187, 51));
            foreach (var tile in regions)
                d.DrawRectangle(shade, new Pen(Brushes.Gold, 1.6), new Rect(tile.X, tile.Y, tile.W, tile.H));
        }
        var bmp = new RenderTargetBitmap(Frame.W, Frame.H, 96, 96, PixelFormats.Pbgra32);
        bmp.Render(visual);
        return bmp;
    }
}
