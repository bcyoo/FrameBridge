using System.Diagnostics;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FrameBridge;

internal sealed class Workspace : Observable, IAsyncDisposable
{
    private readonly Encoder encoder = new();
    private readonly Receiver receiver = new();
    private readonly Wire wire = new();
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private readonly byte[] capture = new byte[768 * 432 * 4];
    private IntPtr desktop;
    private Task pending = Task.CompletedTask;
    private int tick, generation;
    private bool screen, paused, full, force = true;
    public string Full { get; private set; } = "";
    public string Sent { get; private set; } = "";
    public string Savings { get; private set; } = "";
    public string Delay { get; private set; } = "";
    public ImageSource? Left { get; private set; }
    public ImageSource Right => receiver.Image;
    public string Tiles { get; private set; } = "";
    public string Received { get; private set; } = "";
    public string SourceName => !screen ? "SYNTHETIC   /   768 × 432" : desktop != IntPtr.Zero ? "LIVE   /   DXGI" : "LIVE   /   GDI";
    public string PlayLabel => paused ? "다시 시작" : "일시 정지";
    public string ModeLabel => full ? "부분 전송으로 전환" : "전체 전송으로 전환";
    public string CaptureLabel => screen ? "화면 캡처 종료" : "주 화면 캡처 시작";
    public ICommand Mode { get; }
    public ICommand Pause { get; }
    public ICommand Screen { get; }
    public ICommand Reset { get; }
    public Workspace()
    {
        Mode = ActionCommand(() => { full = !full; paused = false; });
        Pause = ActionCommand(() => paused = !paused);
        Reset = ActionCommand(() => { force = true; paused = false; });
        Screen = ActionCommand(() =>
        {
            generation++;
            screen = !screen;
            Native.close_desktop(desktop);
            desktop = screen ? Native.open_desktop() : IntPtr.Zero;
            Array.Clear(capture);
            force = true;
            paused = false;
        });
        timer.Tick += (_, _) =>
        {
            if (pending.IsCompleted && !paused) pending = StepSafe();
        };
    }

    private async Task StepSafe()
    {
        try { await Step(); }
        catch (Exception e) { Status = e.Message; paused = force = true; Refresh(); }
    }

    private async Task Step()
    {
        var source = generation;
        byte[] raw;
        if (screen)
        {
            var result = Native.read_desktop(desktop, capture, capture.Length, 768, 432);
            if (result < 0 && desktop != IntPtr.Zero)
            {
                Native.close_desktop(desktop);
                desktop = IntPtr.Zero;
                force = true;
                return;
            }
            if (result == 0) return;
            if (result != 1) throw new InvalidOperationException("화면을 가져올 수 없습니다.");
            raw = (byte[])capture.Clone();
        }
        else raw = Scene.Generate(tick + 1);
        var watch = Stopwatch.StartNew();
        int seq = ++tick;
        bool key = full || force || seq % 100 == 0;
        force = false;
        var tx = await Task.Run(() => encoder.Encode(raw, seq, key));
        if (source != generation) return;
        var payload = await wire.Transfer(tx.Packet);
        if (source != generation) return;
        if (!receiver.Apply(payload)) { force = true; return; }
        watch.Stop();
        Left = Scene.Mark(raw, tx.Regions);
        Full = $"{tx.Baseline:N0} B";
        Sent = $"{tx.Packet.Length:N0} B";
        Savings = $"{1 - (double)tx.Packet.Length / tx.Baseline:P1}";
        Delay = $"{watch.Elapsed.TotalMilliseconds:0.0} ms";
        int area = tx.Regions.Sum(t => t.W * t.H);
        Tiles = $"갱신 영역 {tx.Regions.Length}개   ·   전체 면적의 {(double)area / (768 * 432):P1}";
        Received = $"프레임  {seq:00000}    /    {(area == 768 * 432 ? "전체 복원" : "변경 영역 갱신")}";
        Status = "현재 프레임의 전송 바이트 비교   ·   처리 시간에 기준 JPEG 인코딩 포함   ·   외부 전송 없음";
        Refresh();
    }

    public async Task OpenAsync(bool preview)
    {
        tick = 40;
        await Step();
        await Step();
        if (!preview) timer.Start();
    }
    public async ValueTask DisposeAsync()
    {
        timer.Stop();
        await pending;
        Native.close_desktop(desktop);
        encoder.Dispose();
        wire.Dispose();
    }
}
