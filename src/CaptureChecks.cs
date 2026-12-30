using System.Windows.Threading;

namespace FrameBridge;

internal sealed class TestReader(Func<CaptureResult> next, Action? release = null) : ICaptureReader
{
    private bool disposed;
    public CaptureResult Read(byte[] pixels)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        Array.Clear(pixels);
        return next();
    }
    public void Dispose()
    {
        if (!disposed) release?.Invoke();
        disposed = true;
    }
}

internal static class CaptureChecks
{
    public static async Task Run()
    {
        var left = new CaptureTarget(11, 0, "L", "left", "Left", -1080, 0, 1080, 1920);
        var right = new CaptureTarget(12, 0, "R", "right", "Right", 0, 0, 1920, 1080);
        var window = new CaptureTarget(13, 42, "", "window", "Window");
        CaptureTarget[] items = [right, left, window];
        var calls = new List<(nint, CaptureBackend)>();
        var results = new Queue<CaptureResult>();
        int disposed = 0;
        await using var model = new Workspace(() => items, (target, backend) =>
        {
            calls.Add((target.Handle, backend));
            return new TestReader(() => results.TryDequeue(out var r) ? r : CaptureResult.Frame,
                () => disposed++);
        });
        async Task<bool> Step(CaptureResult result = CaptureResult.Frame)
        {
            results.Enqueue(result);
            return await model.StepAsync(true);
        }

        var view = new Dashboard { DataContext = model };
        view.Measure(new System.Windows.Size(1180, 840));
        view.Arrange(new System.Windows.Rect(0, 0, 1180, 840));
        await Dispatcher.Yield(DispatcherPriority.DataBind);
        view.TargetBox.SelectedIndex = 1;
        Check.That(model.SelectedTarget == left && !model.IsCapturing, "bound monitor selection does not start capture");
        model.Screen.Execute(null);
        Check.That(await Step() && calls.Single() == (11, CaptureBackend.Dxgi), "selected monitor with negative origin");
        Check.That(!await Step(CaptureResult.Idle) && calls.Count == 1, "DXGI timeout preserves session");
        Check.That(!await Step(CaptureResult.Lost) && await Step() && model.Received.Contains("전체 복원") &&
            calls.Count == 2 && calls[1] == calls[0], "same-backend recovery forces a new base");
        Check.That(!await Step(CaptureResult.Lost) && !await Step(CaptureResult.Lost) && await Step() &&
            calls[^1].Item2 == CaptureBackend.Wgc, "repeated loss switches automatic backend");
        view.MethodBox.SelectedIndex = 3;
        Check.That(await Step() && calls[^1].Item2 == CaptureBackend.Gdi &&
            model.Received.Contains("전체 복원"), "switch backend while capturing");
        items = [right, left with { Handle = 21, Width = 1920, Height = 1080 }, window];
        model.ReloadTargets(true);
        Check.That(await Step() && calls[^1] == (21, CaptureBackend.Gdi) && model.Received.Contains("전체 복원"),
            "display topology refresh keeps only matching monitor identity");
        model.Pause.Execute(null);
        model.ReloadTargets(true);
        model.Reset.Execute(null);
        model.SelectedMethod = CaptureMethod.MonitorOptions[1];
        Check.That(!await model.StepAsync(true) && model.PlayLabel == "다시 시작",
            "display and method changes preserve user pause");
        model.Pause.Execute(null);
        Check.That(await Step() && model.Received.Contains("전체 복원"), "resume applies new display configuration");
        items = [right, window];
        model.ReloadTargets(true);
        Check.That(!model.IsCapturing && !model.HasTarget && model.Left is null,
            "unplugged monitor never replaced by another monitor");
        model.SelectedTarget = window;
        model.Screen.Execute(null);
        Check.That(await Step() && calls[^1] == (13, CaptureBackend.Wgc) && model.Methods.Length == 1,
            "window capture restricted to WGC");
        Check.That(!await Step(CaptureResult.Resized) && await Step() && model.Received.Contains("전체 복원"),
            "new frame pool forces full restoration");
        Check.That(!await Step(CaptureResult.Minimized) && model.Left == null && await Step() &&
            model.Received.Contains("전체 복원"), "minimize clears view and resume restores it");
        Check.That(!await Step(CaptureResult.Gone) && !model.IsCapturing && !model.HasTarget,
            "closed window does not fall back to monitor");
        model.SelectedTarget = right;
        model.Screen.Execute(null);
        Check.That(!await Step(CaptureResult.Denied) && !model.IsCapturing, "denied access stops capture");
        model.Screen.Execute(null);
        model.SelectedMethod = CaptureMethod.MonitorOptions[1];
        Check.That(!await Step(CaptureResult.Lost) && !await Step(CaptureResult.Lost) && !model.IsCapturing &&
            calls[^1].Item2 == CaptureBackend.Dxgi, "explicit backend stops after bounded retries");
        await model.DisposeAsync();
        Check.That(calls.Count == disposed, "all reader generations released");
        await StaleFrame(left, window);
    }

    private static async Task StaleFrame(CaptureTarget a, CaptureTarget b)
    {
        using var resume = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var model = new Workspace(() => [a,b], (_, _) => new TestReader(() =>
        {
            started.TrySetResult();
            if (!resume.Wait(TimeSpan.FromSeconds(3))) throw new TimeoutException();
            return CaptureResult.Frame;
        }));
        model.Screen.Execute(null);
        var pending = model.StepAsync(true);
        await started.Task;
        model.SelectedTarget = b;
        resume.Set();
        Check.That(!await pending && model.Left == null && !model.IsCapturing, "old target cannot publish a late frame");
    }
}
