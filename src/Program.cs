using System.ComponentModel;
using System.Runtime.InteropServices;
using System.IO;
using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace FrameBridge;

internal static class Program
{
    [DllImport("user32")]
    private static extern bool SetProcessDpiAwarenessContext(nint context);

    [DllImport("user32")]
    private static extern bool SetWindowDisplayAffinity(nint window, uint affinity);

    [STAThread]
    public static int Main(string[] args)
    {
        if (args is ["--sd", ..]) args = args[1..];
        // The apphost has a manifest. dotnet FrameBridge.dll also needs physical monitor coordinates.
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063)) SetProcessDpiAwarenessContext(-4);
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.DispatcherUnhandledException += (_, e) =>
        {
            Console.Error.WriteLine(e.Exception);
            e.Handled = true;
            app.Shutdown(1);
        };
        app.Startup += async (_, _) =>
        {
            bool batch = args.Length > 0;
            try
            {
                if (args is ["--soak", var seconds] && int.TryParse(seconds, out int duration))
                {
                    await Soak.Run(duration);
                    app.Shutdown(0);
                    return;
                }
                if (args is ["--check"])
                {
                    await Checks.Run();
                    app.Shutdown(0);
                    return;
                }
                if (args is ["--device-check"] or ["--device-check", "window" or "mobile" or "duplex" or "bench" or "tune"])
                {
                    await DeviceCheck.Run(args.Length == 2 ? args[1] : "pair");
                    app.Shutdown(0);
                    return;
                }
                if (args is ["--check-capture"])
                {
                    await LiveChecks.Run();
                    app.Shutdown(0);
                    return;
                }
                if (args is ["--record-demo", var destination])
                {
                    await DemoExport.Export(destination);
                    app.Shutdown(0);
                    return;
                }
                if (batch && args is not ["--snapshot", _])
                    throw new ArgumentException("Expected --check or --snapshot <image.png>");
                await using var model = new Workspace(batch);
                await model.OpenAsync(batch);
                var view = new Dashboard { DataContext = model };
                if (batch)
                {
                    // Only synthetic inputs are available when rendering a preview.
                    view.Measure(new Size(view.Width, view.Height));
                    view.Arrange(new Rect(0, 0, view.Width, view.Height));
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    view.UpdateLayout();
                    var image = new RenderTargetBitmap((int)view.Width, (int)view.Height, 96, 96, PixelFormats.Pbgra32);
                    image.Render(view);
                    var png = new PngBitmapEncoder();
                    png.Frames.Add(BitmapFrame.Create(image));
                    using var file = File.Create(args[1]);
                    png.Save(file);
                }
                else
                {
                    var closed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
                    var window = new Window
                    {
                        Title = "FrameBridge   /   화면 전송과 부분 렌더링",
                        Width = 1210,
                        Height = 905,
                        MinWidth = 930,
                        MinHeight = 685,
                        Background = new SolidColorBrush(Color.FromRgb(12, 19, 28)),
                        WindowStartupLocation = WindowStartupLocation.CenterScreen,
                        Content = new System.Windows.Controls.Viewbox { Child = view }
                    };
                    window.SourceInitialized += (_, _) =>
                    {
                        var handle = new WindowInteropHelper(window).Handle;
                        model.ExcludePreview = enabled => SetWindowDisplayAffinity(handle, enabled ? 0x11u : 0u);
                        HwndSource.FromHwnd(new WindowInteropHelper(window).Handle)?.AddHook(
                            (nint hwnd, int msg, nint w, nint l, ref bool handled) =>
                            {
                                const int WM_DISPLAYCHANGE = 0x007e, WM_DPICHANGED = 0x02e0;
                                const int WM_SETTINGCHANGE = 0x001a, SPI_SETLOGICALDPIOVERRIDE = 0x009f;
                                if (msg == WM_DISPLAYCHANGE || msg == WM_DPICHANGED ||
                                    msg == WM_SETTINGCHANGE && w == SPI_SETLOGICALDPIOVERRIDE)
                                    window.Dispatcher.InvokeAsync(() => model.ReloadTargets(true));
                                return 0;
                            });
                    };
                    window.Closed += (_, _) => closed.TrySetResult();
                    window.Show();
                    await closed.Task;
                }
            }
            catch (Exception ex)
            {
                if (!batch) MessageBox.Show(ex.Message, "FrameBridge", MessageBoxButton.OK, MessageBoxImage.Error);
                Console.Error.WriteLine(ex);
                app.Shutdown(1);
                return;
            }
            app.Shutdown(0);
        };
        return app.Run();
    }
}

internal abstract class Observable : INotifyPropertyChanged
{
    public event PropertyChangedEventHandler? PropertyChanged;
    protected void Refresh(string? name = null) => PropertyChanged?.Invoke(this, new(name));
    public string Status { get; protected set; } = "준비 중";
    protected ICommand ActionCommand(Action action) => new UiAction(() =>
    {
        try { action(); }
        catch (Exception ex) { Status = ex.Message; }
        Refresh();
    });
    private sealed class UiAction(Action execute) : ICommand
    {
        public bool CanExecute(object? parameter) => true;
        public void Execute(object? parameter) => execute();
        public event EventHandler? CanExecuteChanged { add { } remove { } }
    }
}

internal static class Check
{
    public static void That(bool passed, string description)
    {
        if (!passed) throw new InvalidOperationException(description);
        Console.WriteLine("PASS  " + description);
    }
}
