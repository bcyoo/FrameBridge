namespace FrameBridge;

internal enum CaptureResult
{
    Unsupported = -4, Denied = -3, Gone = -2, Lost = -1, Idle = 0,
    Frame = 1, Minimized = 2, Resized = 3, Exhausted = 4
}

internal readonly record struct CaptureSample(CaptureResult Result, CaptureBackend Backend);
internal interface ICaptureReader : IDisposable
{
    CaptureResult Read(byte[] target);
}

internal sealed class NativeCaptureReader : ICaptureReader
{
    private readonly DesktopHandle handle;
    public NativeCaptureReader(CaptureTarget target, CaptureBackend backend)
    {
        handle = Native.open_source(backend, target.Handle, target.ProcessId, target.Device);
        if (handle.IsInvalid)
        {
            handle.Dispose();
            throw new InvalidOperationException("캡처 대상을 열 수 없습니다.");
        }
    }

    public CaptureResult Read(byte[] target) =>
        (CaptureResult)Native.read_desktop(handle, target, target.Length, Frame.W, Frame.H);
    public void Dispose() => handle.Dispose();
}

// Reopen the same backend once before trying the next eligible one. Never widen a window to a monitor.
internal sealed class DesktopCapture : IDisposable
{
    private readonly CaptureTarget target;
    private readonly CaptureBackend[] order;
    private readonly Func<CaptureTarget, CaptureBackend, ICaptureReader> open;
    private ICaptureReader? reader;
    private int index, losses, initialWaits;
    private bool received, minimized, disposed;

    internal DesktopCapture(CaptureTarget target, CaptureBackend method,
        Func<CaptureTarget, CaptureBackend, ICaptureReader> open)
    {
        this.target = target;
        this.open = open;
        order = target.IsWindow ? [CaptureBackend.Wgc] :
            method == CaptureBackend.Auto ? [CaptureBackend.Dxgi, CaptureBackend.Wgc, CaptureBackend.Gdi] : [method];
    }

    public CaptureSample Read(byte[] pixels)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        var backend = order[index];
        reader ??= open(target, backend);
        var result = reader.Read(pixels);
        if (result == CaptureResult.Frame)
        {
            received = true;
            minimized = false;
            initialWaits = losses = 0;
            return new(result, backend);
        }
        if (result == CaptureResult.Idle)
        {
            // An idle desktop may legitimately have no changes indefinitely.
            if (received || ++initialWaits < 34) return new(result, backend);
            result = CaptureResult.Lost;
        }
        initialWaits = 0;
        received = false;
        if (result == CaptureResult.Resized) return new(result, backend); // WGC already recreated its pool.
        if (result == CaptureResult.Minimized)
        {
            if (!minimized) Release();
            minimized = true;
            return new(result, backend);
        }
        Release();
        if (result is CaptureResult.Denied or CaptureResult.Gone) return new(result, backend);
        if (result != CaptureResult.Unsupported && ++losses < 2) return new(CaptureResult.Lost, backend);
        if (index + 1 == order.Length) return new(CaptureResult.Exhausted, backend);
        losses = 0;
        return new(CaptureResult.Lost, order[++index]);
    }

    private void Release()
    {
        reader?.Dispose();
        reader = null;
    }

    public void Dispose()
    {
        disposed = true;
        Release();
    }
}
