using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FrameBridge;

// Only --check-capture starts this test. No frame, window title, or device ID is written to disk.
internal static class LiveChecks
{
    [DllImport("user32", SetLastError = true)]
    private static extern bool SetWindowPos(nint h, nint insertAfter, int x, int y, int w, int height, uint flags);

    private sealed class LoseOnce(ICaptureReader inner, Func<bool> lose) : ICaptureReader
    {
        public CaptureResult Read(byte[] pixels) => lose() ? CaptureResult.Lost : inner.Read(pixels);
        public void Dispose() => inner.Dispose();
    }

    public static async Task Run()
    {
        CaptureTarget[] monitors = CaptureCatalog.List().Where(t => !t.IsWindow).ToArray();
        Check.That(monitors.Length > 0, $"interactive monitors {monitors.Length}");
        var marker = new Window
        {
            WindowStyle = WindowStyle.None, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false,
            ShowActivated = false, Topmost = true, Width = 320, Height = 180, Background = Brushes.Teal,
            Title = "FrameBridge capture check"
        };
        marker.Show();
        var hwnd = new WindowInteropHelper(marker).Handle;
        try
        {
            int index = 0;
            foreach (var monitor in monitors)
            {
                index++;
                Place(hwnd, monitor, 320, 180);
                bool inject = false;
                int opens = 0;
                await using var model = new Workspace(() => [monitor], (target, backend) =>
                {
                    opens++;
                    return new LoseOnce(new NativeCaptureReader(target, backend), () => inject);
                });
                foreach (var method in CaptureMethod.MonitorOptions.Skip(1))
                {
                    var color = Color.FromRgb((byte)(index * 30 + 20), (byte)(50 * (int)method.Backend + 35), 183);
                    marker.Background = new SolidColorBrush(color);
                    await Settle();
                    model.SelectedMethod = method;
                    if (!model.IsCapturing) model.Screen.Execute(null);
                    await ExpectColor(model, color, method.Backend);
                    Check.That(model.SourceName.Contains(method.Backend.ToString().ToUpperInvariant()),
                        $"monitor {index}, {monitor.Width}x{monitor.Height}, negative X {monitor.X < 0}, {method.Backend}");
                    if (method.Backend != CaptureBackend.Dxgi) continue;
                    int before = opens;
                    inject = true;
                    if (await model.StepAsync(true)) throw new InvalidOperationException("Injected loss accepted");
                    inject = false;
                    await ExpectColor(model, color, method.Backend);
                    Check.That(opens == before + 1 && model.Received.Contains("전체 복원"),
                        "injected DXGI loss followed by real recreation and full frame");
                }
                model.Screen.Execute(null);
            }

            var target = CaptureCatalog.List(0).Single(t => t.IsWindow && t.Handle == hwnd);
            Check.That(!CaptureCatalog.List().Any(t => t.IsWindow && t.Handle == hwnd),
                "window picker excludes the capturing process");
            await using var window = new Workspace(() => [monitors[0], target],
                (t, backend) => new NativeCaptureReader(t, backend));
            var dashboard = new Dashboard { DataContext = window };
            dashboard.Measure(new Size(1180, 840));
            dashboard.Arrange(new Rect(0, 0, 1180, 840));
            await Dispatcher.Yield(DispatcherPriority.DataBind);
            dashboard.TargetBox.SelectedIndex = 1;
            Check.That(window.SelectedTarget == target && !dashboard.MethodBox.IsEnabled, "window selection binds WGC");
            marker.Background = Brushes.Coral;
            await Settle();
            window.Screen.Execute(null);
            await ExpectColor(window, Colors.Coral, CaptureBackend.Wgc);
            Check.That(window.SourceName.Contains("WINDOW"), "WGC window pixel through JPEG, TCP and WPF");
            Place(hwnd, monitors[0], 240, 320);
            marker.Background = Brushes.LimeGreen;
            await Settle();
            await ExpectColor(window, Colors.LimeGreen, CaptureBackend.Wgc);
            Check.That(window.Received.Contains("전체 복원") && Pixel(window, 20, Frame.H / 2).G < 10,
                "window resize and portrait letterbox");
            marker.WindowState = WindowState.Minimized;
            await Settle();
            Check.That(!await window.StepAsync(true) && window.Left is null, "real minimized window");
            marker.WindowState = WindowState.Normal;
            marker.Background = Brushes.DodgerBlue;
            await Settle();
            await ExpectColor(window, Colors.DodgerBlue, CaptureBackend.Wgc);
            Check.That(window.Received.Contains("전체 복원"), "restored window starts with key frame");
            marker.Close();
            Check.That(!await window.StepAsync(true) && !window.IsCapturing && window.Left is null,
                "window close stops capture");
        }
        finally { if (marker.IsVisible) marker.Close(); }
    }

    private static void Place(nint hwnd, CaptureTarget monitor, int width, int height)
    {
        if (!SetWindowPos(hwnd, -1, monitor.X + (monitor.Width - width) / 2,
            monitor.Y + (monitor.Height - height) / 2, width, height, 0x0010))
            throw new InvalidOperationException("Could not place test window");
    }

    private static async Task Settle()
    {
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(140);
    }

    private static Color Pixel(Workspace model, int x, int y)
    {
        var pixel = new byte[4];
        ((BitmapSource)model.Right).CopyPixels(new Int32Rect(x, y, 1, 1), pixel, 4, 0);
        return Color.FromRgb(pixel[2], pixel[1], pixel[0]);
    }

    private static async Task ExpectColor(Workspace model, Color expected, CaptureBackend backend)
    {
        for (int i = 0; i < 82; i++)
        {
            if (await model.StepAsync(true))
            {
                var actual = Pixel(model, Frame.W / 2, Frame.H / 2);
                if (Math.Abs(actual.R - expected.R) <= 10 && Math.Abs(actual.G - expected.G) <= 10 &&
                    Math.Abs(actual.B - expected.B) <= 10) return;
            }
            if (!model.IsCapturing) break;
            await Task.Delay(60);
        }
        throw new InvalidOperationException($"Marker check failed for {backend}. {model.Status}");
    }
}
