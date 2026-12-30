namespace FrameBridge;

// A reader is leased to one capture task at a time. An invalid handle selects GDI.
internal sealed class DesktopCapture : IDisposable
{
    private readonly Func<byte[], int> dxgi, gdi;
    private DesktopHandle? handle;
    private bool fallback, disposed;
    public string Name => fallback ? "LIVE   /   GDI" : "LIVE   /   DXGI";

    public DesktopCapture()
    {
        dxgi = target =>
        {
            handle ??= Native.open_desktop();
            return handle.IsInvalid ? -1 : Native.read_desktop(handle, target, target.Length, Frame.W, Frame.H);
        };
        gdi = target =>
        {
            handle ??= new DesktopHandle();
            return Native.read_desktop(handle, target, target.Length, Frame.W, Frame.H);
        };
    }

    internal DesktopCapture(Func<byte[], int> dxgi, Func<byte[], int> gdi)
    {
        this.dxgi = dxgi;
        this.gdi = gdi;
    }

    public int Read(byte[] target)
    {
        ObjectDisposedException.ThrowIf(disposed, this);
        if (fallback) return gdi(target);
        int result = dxgi(target);
        if (result >= 0) return result;
        handle?.Dispose();
        handle = null;
        fallback = true;
        return gdi(target);
    }

    public void Dispose()
    {
        disposed = true;
        handle?.Dispose();
    }
}
