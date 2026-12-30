using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace FrameBridge;

// WGC creation, polling, revocation and teardown all run on one MTA thread.
internal sealed class CaptureWorker : IAsyncDisposable
{
    private sealed record Request(CaptureTarget Target, CaptureBackend Method, byte[] Pixels,
        TaskCompletionSource<CaptureSample> Done);
    private readonly BlockingCollection<Request?> requests = new();
    private readonly TaskCompletionSource stopped = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Func<CaptureTarget, CaptureBackend, ICaptureReader> open;
    private bool closing;

    [DllImport("combase.dll")] private static extern int RoInitialize(int type);
    [DllImport("combase.dll")] private static extern void RoUninitialize();

    internal CaptureWorker(Func<CaptureTarget, CaptureBackend, ICaptureReader> open)
    {
        this.open = open;
        var thread = new Thread(Run) { Name = "FrameBridge capture", IsBackground = true };
        thread.SetApartmentState(ApartmentState.MTA);
        thread.Start();
    }

    // One UI producer. It awaits each read before submitting the next one.
    public Task<CaptureSample> ReadAsync(CaptureTarget target, CaptureBackend method, byte[] pixels)
    {
        ObjectDisposedException.ThrowIf(closing, this);
        var done = new TaskCompletionSource<CaptureSample>(TaskCreationOptions.RunContinuationsAsynchronously);
        requests.Add(new(target, method, pixels, done));
        return done.Task;
    }

    public void Reset()
    {
        if (!closing) requests.Add(null);
    }

    private void Run()
    {
        DesktopCapture? capture = null;
        int hr = RoInitialize(1);
        try
        {
            CaptureTarget? previous = null;
            CaptureBackend method = default;
            foreach (var request in requests.GetConsumingEnumerable())
            {
                if (request is null)
                {
                    capture?.Dispose();
                    capture = null;
                    continue;
                }
                try
                {
                    Marshal.ThrowExceptionForHR(hr);
                    if (previous != request.Target || method != request.Method)
                    {
                        capture?.Dispose();
                        capture = null;
                        previous = request.Target;
                        method = request.Method;
                    }
                    capture ??= new DesktopCapture(request.Target, request.Method, open);
                    request.Done.TrySetResult(capture.Read(request.Pixels));
                }
                catch (Exception ex)
                {
                    capture?.Dispose();
                    capture = null;
                    request.Done.TrySetException(ex);
                }
            }
        }
        finally
        {
            capture?.Dispose();
            if (hr >= 0) RoUninitialize();
            requests.Dispose();
            stopped.TrySetResult();
        }
    }

    public ValueTask DisposeAsync()
    {
        if (!closing)
        {
            closing = true;
            requests.CompleteAdding();
        }
        return new ValueTask(stopped.Task);
    }
}
