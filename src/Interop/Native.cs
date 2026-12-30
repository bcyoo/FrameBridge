using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace FrameBridge;

internal sealed class FrameEngineHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public FrameEngineHandle() : base(true) { }
    protected override bool ReleaseHandle() { Native.destroy_history(handle); return true; }
}

internal sealed class DesktopHandle : SafeHandleZeroOrMinusOneIsInvalid
{
    public DesktopHandle() : base(true) { }
    protected override bool ReleaseHandle() { Native.close_desktop(handle); return true; }
}

internal static class Native
{
    private const string Lib = "framecore";
    [DllImport(Lib)] internal static extern FrameEngineHandle start_history(int w, int h);
    [DllImport(Lib)] internal static extern void destroy_history(IntPtr handle);
    [DllImport(Lib)] internal static extern int prepare_frame_mode(FrameEngineHandle state, byte[] src,
        int size, int stride, int tile, [Out] Tile[] boxes, int capacity,
        [MarshalAs(UnmanagedType.I1)] bool full, out ulong ticket, [MarshalAs(UnmanagedType.I1)] bool optimized);
    [DllImport(Lib)] internal static extern int finish_frame(FrameEngineHandle state, ulong ticket,
        [MarshalAs(UnmanagedType.I1)] bool accepted);
    [DllImport(Lib)] internal static extern int jpeg_bound(int width, int height);
    [DllImport(Lib)] internal static extern int encode_bgra(byte[] pixels, int bytes, int offset,
        int stride, int w, int h, [Out] byte[] jpeg, int capacity);
    [DllImport(Lib)] internal static extern int decode_bgra(byte[] jpeg, int bytes, int offset,
        int length, [In, Out] byte[] pixels, int capacity, int start, int stride, int w, int h);
    [DllImport(Lib, CharSet = CharSet.Unicode, ExactSpelling = true)]
    internal static extern DesktopHandle open_source(CaptureBackend backend, nint target, uint processId, string device);
    [DllImport(Lib)] internal static extern int read_desktop(DesktopHandle handle,
        [Out] byte[] dst, int size, int w, int h);
    [DllImport(Lib)] internal static extern void close_desktop(IntPtr handle);
}
