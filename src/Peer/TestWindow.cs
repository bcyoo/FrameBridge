using System.Globalization;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace FrameBridge;

// A private, moving target for the explicitly requested USB test. Never capture a monitor.
internal sealed class TestWindow : FrameworkElement
{
    private int tick;
    private readonly Typeface face = new("Consolas");
    protected override void OnRender(DrawingContext dc)
    {
        dc.PushTransform(new ScaleTransform(ActualWidth / 768, ActualHeight / 432));
        SolidColorBrush ColorOf(uint c) => new(Color.FromRgb((byte)(c >> 16), (byte)(c >> 8), (byte)c));
        void Text(string s, int size, uint color, int x, int y) => dc.DrawText(
            new FormattedText(s, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size,
                ColorOf(color), VisualTreeHelper.GetDpi(this).PixelsPerDip), new Point(x,y));
        dc.DrawRectangle(ColorOf(0x0b1523), null, new Rect(0,0,768,432));
        Text("FRAMEBRIDGE    /    WINDOWS", 17, 0x60dfc4, 35, 27);
        Text("WGC   >   TLS   >   OPENGL ES", 16, 0xa0b5cb, 460, 27);
        Text("Window capture", 36, 0xf3f9ff, 32, 65);
        Text($"FRAME   {tick:D5}", 24, 0xffcc70, 548, 77);
        var pen = new Pen(ColorOf(0x22374e), 1);
        for (int x=36; x<=732; x+=29) dc.DrawLine(pen, new Point(x,132), new Point(x,270));
        for (int y=132; y<=270; y+=23) dc.DrawLine(pen, new Point(36,y), new Point(732,y));
        var wave = new Pen(ColorOf(0x5fe3c3), 3);
        Point Signal(double x) => new(x, 200-46*Math.Sin(x*.025)*Math.Cos(x*.009));
        for (int x=36; x<732; x+=2) dc.DrawLine(wave, Signal(x), Signal(x+2));
        int cursor = 40 + tick*11%688;
        dc.DrawLine(new Pen(ColorOf(0xffcc70),2), new Point(cursor,132), new Point(cursor,270));
        dc.DrawEllipse(ColorOf(0xffcc70), null, Signal(cursor), 7, 7);
        uint[] colors = [0xf8735c, 0xffc761, 0x5fdfae, 0x42c9f2, 0x668cf5];
        for (int i=0; i<colors.Length; i++)
            dc.DrawRoundedRectangle(ColorOf(colors[i]), null, new Rect(36+i*140,304,134,56), 5, 5);
        Text("01   /   DESKTOP", 15, 0x98b2c9, 36, 384);
        Text(Frame.Size + "   /   JPEG 82", 15, 0x98b2c9, 526, 384);
        dc.Pop();
    }

    internal static async Task Send(DesktopStream sender, CancellationToken token)
    {
        var target = new TestWindow();
        var marker = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, Width = Frame.W, Height = Frame.H, Content = target,
            WindowStartupLocation = WindowStartupLocation.CenterScreen, Title = "FrameBridge • Windows test"
        };
        marker.Show();
        try
        {
            var handle = new WindowInteropHelper(marker).Handle;
            var source = CaptureCatalog.List(0).Single(t => t.IsWindow && t.Handle == handle);
            await using var worker = new CaptureWorker((t, b) => new NativeCaptureReader(t, b));
            var bgra = new byte[Frame.Bytes];
            sender.Enable(true);
            while (!token.IsCancellationRequested)
            {
                if (!sender.Enabled) { await Task.Delay(32, token); continue; }
                target.tick++;
                target.InvalidateVisual();
                await Task.Delay(32, token);
                var sample = await worker.ReadAsync(source, CaptureBackend.Wgc, bgra);
                if (sample.Result == CaptureResult.Frame) sender.Submit(bgra);
                else if (sample.Result is not (CaptureResult.Idle or CaptureResult.Resized))
                    throw new InvalidOperationException("Test window unavailable");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally { marker.Close(); }
    }
}
