using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace FrameBridge;

internal sealed class Workspace : Observable, IAsyncDisposable
{
    private readonly Receiver receiver = new();
    private readonly Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
    private readonly DispatcherTimer timer = new() { Interval = TimeSpan.FromMilliseconds(90) };
    private readonly FrameBufferPool buffers = new();
    private readonly FramePipeline pipeline;
    private readonly Func<DesktopCapture> openDesktop;
    private DesktopCapture? desktop;
    private Task pending = Task.CompletedTask;
    private Task? shutdown;
    private int tick = 40, generation;
    private bool screen, paused, full, closing, measure = true;

    public string Full { get; private set; } = "—";
    public string Sent { get; private set; } = "—";
    public string Savings { get; private set; } = "—";
    public string Delay { get; private set; } = "—";
    public ImageSource? Left { get; private set; }
    public ImageSource Right => receiver.Image;
    public string Tiles { get; private set; } = "";
    public string Received { get; private set; } = "";
    public string SourceName { get; private set; } = "SYNTHETIC   /   768 × 432";
    public string PlayLabel => paused ? "다시 시작" : "일시 정지";
    public string ModeLabel => full ? "부분 전송으로 전환" : "전체 전송으로 전환";
    public string CaptureLabel => screen ? "화면 캡처 종료" : "주 화면 캡처 시작";
    public string MeasureLabel => measure ? "기준 측정 끄기" : "기준 측정 켜기";
    public ICommand Mode { get; }
    public ICommand Pause { get; }
    public ICommand Screen { get; }
    public ICommand Reset { get; }
    public ICommand Measure { get; }

    public Workspace() : this(() => new DesktopCapture()) { }

    internal Workspace(Func<DesktopCapture> openDesktop)
    {
        this.openDesktop = openDesktop;
        pipeline = new FramePipeline(
            (item, token) => dispatcher.InvokeAsync(() => Present(item), DispatcherPriority.Normal, token).Task,
            (epoch, error) => dispatcher.InvokeAsync(() => Fail(epoch, error)).Task);
        Mode = ActionCommand(() => { full = !full; Restart(); });
        Measure = ActionCommand(() => { measure = !measure; Restart(); });
        Pause = ActionCommand(() =>
        {
            generation++;
            paused = !paused;
            Status = paused ? "일시 정지" : "다음 화면을 전체 프레임으로 복원합니다.";
        });
        Reset = ActionCommand(Restart);
        Screen = ActionCommand(() =>
        {
            Restart();
            screen = !screen;
            desktop?.Dispose();
            desktop = null;
            Left = null;
            receiver.Clear();
            Full = Sent = Savings = Delay = "—";
            Received = Tiles = "";
            SourceName = screen ? "LIVE   /   연결 중" : "SYNTHETIC   /   768 × 432";
        });
        timer.Tick += OnTick;
    }

    private void Restart()
    {
        generation++;
        paused = false;
        Status = "다음 화면을 전체 프레임으로 복원합니다.";
    }

    private void OnTick(object? sender, EventArgs e)
    {
        if (pending.IsCompleted && !paused && !closing) pending = CaptureSafe();
    }

    private async Task CaptureSafe()
    {
        int epoch = generation;
        try { await StepAsync(); }
        catch (Exception e) { Fail(epoch, e); }
    }

    private void Fail(int epoch, Exception error)
    {
        if (epoch != generation || closing) return;
        generation++;
        Status = error.Message;
        paused = true;
        Refresh();
    }

    // Capture has exclusive ownership until the buffer enters the channel.
    internal async Task<bool> StepAsync(bool waitForPresentation = false)
    {
        dispatcher.VerifyAccess();
        if (closing || paused) return false;
        int epoch = generation;
        FrameBufferPool.Lease? lease = buffers.Rent();
        string name = "SYNTHETIC   /   768 × 432";
        try
        {
            if (screen)
            {
                // Move ownership out of the UI while a native call is in flight.
                DesktopCapture? handle = desktop ?? openDesktop();
                desktop = null;
                try
                {
                    var target = lease.Pixels;
                    int result = await Task.Run(() => handle.Read(target));
                    if (epoch != generation || closing) return false;
                    name = handle.Name;
                    if (result < 0) throw new InvalidOperationException("화면을 가져올 수 없습니다.");
                    desktop = handle;
                    handle = null;
                    if (result == 0) return false;
                }
                finally { handle?.Dispose(); }
            }
            else Scene.Generate(++tick, lease.Pixels);
            var done = waitForPresentation ? new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously) : null;
            pipeline.Submit(new Capture(lease, epoch, full, measure, name, done));
            lease = null;
            return done is null || await done.Task;
        }
        finally { lease?.Dispose(); }
    }

    private bool Present(Delivery delivery)
    {
        dispatcher.VerifyAccess();
        if (closing || delivery.Input.Generation != generation || paused) return false;
        var frame = delivery.Frame;
        if (!receiver.Apply(frame)) return false;
        delivery.Processing.Stop();
        Left = Scene.Mark(delivery.Input.Lease.Pixels, frame.Regions);
        SourceName = delivery.Input.Source;
        Full = delivery.Baseline is int baseline ? $"{baseline:N0} B" : "—";
        Sent = $"{delivery.Sent:N0} B";
        Savings = delivery.Baseline is int total ? $"{1 - (double)delivery.Sent / total:P1}" : "—";
        Delay = $"{delivery.Processing.Elapsed.TotalMilliseconds:0.0} ms";
        int area = frame.Regions.Sum(t => t.W * t.H);
        Tiles = $"갱신 영역 {frame.Regions.Length}개   ·   전체 면적의 {(double)area / (Frame.W * Frame.H):P1}";
        string kind = frame.Basis == 0 ? "전체 복원" : area == 0 ? "변경 없음" : "변경 영역 갱신";
        Received = $"프레임  {frame.Sequence:00000}    /    {kind}";
        Status = measure ? "비교용 전체 JPEG 포함   ·   타일 비교부터 수신 화면 갱신까지   ·   외부 전송 없음"
                         : "비교용 전체 JPEG 생략   ·   타일 비교부터 수신 화면 갱신까지   ·   외부 전송 없음";
        Refresh();
        return true;
    }

    public async Task OpenAsync(bool preview)
    {
        await StepAsync(true);
        await StepAsync(true);
        if (!preview) timer.Start();
    }

    public ValueTask DisposeAsync() => new(shutdown ??= CloseAsync());

    private async Task CloseAsync()
    {
        closing = true;
        generation++;
        timer.Stop();
        timer.Tick -= OnTick;
        var stopped = pipeline.DisposeAsync().AsTask();
        try { await Task.WhenAll(pending, stopped); }
        finally { desktop?.Dispose(); }
    }
}
