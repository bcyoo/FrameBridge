using System.Runtime.InteropServices;
using System.Text;

namespace FrameBridge;

internal enum CaptureBackend { Auto, Dxgi, Wgc, Gdi }
internal sealed record CaptureMethod(CaptureBackend Backend, string Label)
{
    public static readonly CaptureMethod[] MonitorOptions =
    [
        new(CaptureBackend.Auto, "자동 · DXGI 우선"),
        new(CaptureBackend.Dxgi, "DXGI"),
        new(CaptureBackend.Wgc, "Windows Graphics Capture"),
        new(CaptureBackend.Gdi, "GDI")
    ];
    public static readonly CaptureMethod[] WindowOptions = [MonitorOptions[2]];
}

internal sealed record CaptureTarget(nint Handle, uint ProcessId, string Device, string Identity,
    string Label, int X = 0, int Y = 0, int Width = 0, int Height = 0)
{
    public bool IsWindow => ProcessId != 0;
    public static readonly CaptureTarget Example = new(0, 0, "", "example", "모니터 1   ·   1920 × 1080   ·   주 화면");
}

// Titles stay in the local selector. The transport receives neither HWNDs nor names.
internal static class CaptureCatalog
{
    [StructLayout(LayoutKind.Sequential)]
    private struct Bounds { internal int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MonitorInfo
    {
        internal int Size;
        internal Bounds Monitor, Work;
        internal int Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Device;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DisplayDevice
    {
        internal int Size;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] internal string Name;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Description;
        internal uint Flags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Path;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 128)] internal string Key;
    }

    private delegate bool MonitorCallback(nint monitor, nint dc, nint rect, nint state);
    private delegate bool WindowCallback(nint hwnd, nint state);
    [DllImport("user32")] private static extern bool EnumDisplayMonitors(nint dc, nint clip, MonitorCallback cb, nint state);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool GetMonitorInfo(nint h, ref MonitorInfo info);
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern bool EnumDisplayDevices(
        string device, uint index, ref DisplayDevice display, uint flags);
    [DllImport("user32")] private static extern bool EnumWindows(WindowCallback cb, nint state);
    [DllImport("user32")] private static extern bool IsWindowVisible(nint h);
    [DllImport("user32")] private static extern uint GetWindowThreadProcessId(nint h, out uint pid);
    [DllImport("user32")] private static extern int GetWindowLongW(nint h, int index);
    [DllImport("user32")] private static extern nint GetShellWindow();
    [DllImport("user32", CharSet = CharSet.Unicode)] private static extern int GetWindowText(
        nint h, StringBuilder text, int length);
    [DllImport("dwmapi")] private static extern int DwmGetWindowAttribute(nint h, int attr, out int value, int size);

    internal static CaptureTarget[] List() => List((uint)Environment.ProcessId);

    internal static CaptureTarget[] List(uint excludedProcess)
    {
        var monitors = new List<(CaptureTarget Item, bool Primary)>();
        EnumDisplayMonitors(0, 0, (handle, _, _, _) =>
        {
            var info = new MonitorInfo { Size = Marshal.SizeOf<MonitorInfo>() };
            if (!GetMonitorInfo(handle, ref info)) return true;
            var area = info.Monitor;
            int w = area.Right - area.Left, h = area.Bottom - area.Top;
            var display = new DisplayDevice { Size = Marshal.SizeOf<DisplayDevice>() };
            string id = EnumDisplayDevices(info.Device, 0, ref display, 1) && !string.IsNullOrEmpty(display.Path)
                ? display.Path : $"{info.Device}/{handle}";
            bool primary = (info.Flags & 1) != 0;
            string number = info.Device.Split("DISPLAY").Last();
            string label = $"모니터 {number}   ·   {w} × {h}" + (primary ? "   ·   주 화면" : "");
            monitors.Add((new(handle, 0, info.Device, id, label, area.Left, area.Top, w, h), primary));
            return true;
        }, 0);
        var windows = new List<CaptureTarget>();
        var shell = GetShellWindow();
        EnumWindows((handle, _) =>
        {
            uint thread = GetWindowThreadProcessId(handle, out var pid);
            if (thread == 0 || pid == excludedProcess || handle == shell || !IsWindowVisible(handle) ||
                (GetWindowLongW(handle, -20) & 0x80) != 0 ||
                DwmGetWindowAttribute(handle, 14, out int cloaked, sizeof(int)) == 0 && cloaked != 0)
                return true;
            var text = new StringBuilder(260);
            if (GetWindowText(handle, text, text.Capacity) == 0) return true;
            string title = text.ToString().Trim().Replace('\r', ' ').Replace('\n', ' ');
            if (title.Length > 0)
                windows.Add(new(handle, pid, "", $"w/{pid}/{thread}/{handle}", $"창   ·   {title}"));
            return true;
        }, 0);
        return monitors.OrderByDescending(m => m.Primary).ThenBy(m => m.Item.X).Select(m => m.Item)
            .Concat(windows.OrderBy(w => w.Label)).ToArray();
    }
}
