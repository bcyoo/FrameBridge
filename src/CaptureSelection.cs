using System.Windows.Input;

namespace FrameBridge;

internal sealed partial class Workspace
{
    private readonly Func<CaptureTarget[]> enumerate;
    private readonly Func<CaptureTarget, CaptureBackend, ICaptureReader> open;
    private CaptureTarget? selected;
    private CaptureMethod method = CaptureMethod.MonitorOptions[0];
    private bool suspended;

    public CaptureTarget[] Targets { get; private set; } = [];
    public CaptureMethod[] Methods => selected?.IsWindow == true ?
        CaptureMethod.WindowOptions : CaptureMethod.MonitorOptions;
    public ICommand RefreshTargets { get; }
    public bool CanSwitchMethod => selected is { IsWindow: false };
    public bool HasTarget => selected != null;
    public bool IsCapturing => screen;
    public CaptureTarget? SelectedTarget
    {
        get => selected;
        set
        {
            if (value is null || value == selected || !Targets.Contains(value)) return;
            bool wasWindow = selected?.IsWindow == true;
            if (screen) ToggleCapture();
            selected = value;
            if (value.IsWindow || wasWindow) method = Methods[0];
            Status = value.IsWindow ? "선택한 창만 공유합니다. 캡처 시작을 눌러 주세요."
                : "선택한 모니터의 전체 화면을 사용합니다. 캡처 시작을 눌러 주세요.";
            Refresh();
        }
    }

    public CaptureMethod SelectedMethod
    {
        get => method;
        set
        {
            if (value == null || method == value || !Methods.Contains(value)) return;
            method = value;
            if (screen)
            {
                Reconfigure("선택한 방식으로 다시 연결합니다.");
            }
            Refresh();
        }
    }

    // Never substitute a different target for an active session after a display change.
    internal void ReloadTargets(bool topologyChanged)
    {
        if (closing) return;
        var before = selected;
        var items = enumerate();
        var match = before == null ? null : items.FirstOrDefault(t => t.Identity == before.Identity);
        bool missing = before != null && match == null;
        if (screen && missing)
        {
            ToggleCapture();
            paused = true;
            SourceName = "CAPTURE   /   STOPPED";
        }
        Targets = items;
        selected = missing ? null : match ?? items.FirstOrDefault();
        if (selected?.IsWindow == true || before?.IsWindow == true && missing) method = Methods[0];
        if (missing) Status = "선택한 대상이 사라졌습니다. 새 대상을 선택하세요.";
        else if (screen && (topologyChanged || before != selected))
        {
            Reconfigure("디스플레이 변경을 감지해 캡처를 다시 연결합니다.");
        }
        Refresh();
    }

    private void Reconfigure(string message)
    {
        generation++;
        worker?.Reset();
        ClearImages();
        Status = paused ? "일시 정지 중입니다. 다시 시작을 누르면 새 설정으로 연결합니다." : message;
    }

    private void ToggleCapture()
    {
        if (!screen && selected is null) { Status = "캡처 대상을 선택하세요."; return; }
        Restart();
        screen = !screen;
        paused = false;
        ClearImages();
        Status = screen ? "선택한 대상의 첫 화면을 기다리는 중입니다." : "합성 화면으로 돌아갑니다.";
    }

    private void ClearImages()
    {
        desktop?.Enable(false);
        suspended = false;
        Left = null;
        receiver.Clear();
        Full = Sent = Savings = Delay = "—";
        Received = Tiles = "";
        SourceName = screen ? "LIVE   /   연결 중" : "SYNTHETIC   /   768 × 432";
    }

    private void HandleCaptureState(CaptureSample sample)
    {
        if (sample.Result == CaptureResult.Idle) return;
        if (sample.Result == CaptureResult.Minimized && suspended) return;
        generation++;
        ClearImages();
        switch (sample.Result)
        {
            case CaptureResult.Minimized:
                suspended = true;
                Status = "창이 최소화됐습니다. 복원하면 캡처를 재개합니다.";
                break;
            case CaptureResult.Resized:
                Status = "캡처 크기 또는 배율이 바뀌어 전체 화면을 다시 받습니다.";
                break;
            case CaptureResult.Lost:
                Status = $"캡처 연결이 끊겼습니다. {sample.Backend.ToString().ToUpperInvariant()} 방식으로 복구합니다.";
                break;
            default:
                screen = false;
                paused = true;
                worker?.Reset();
                SourceName = "CAPTURE   /   STOPPED";
                Status = sample.Result switch
                {
                    CaptureResult.Gone => "대상이 닫혔거나 연결이 해제됐습니다. 목록을 갱신하세요.",
                    CaptureResult.Denied => "캡처가 거부되어 중지했습니다. 권한과 보호 설정을 확인하세요.",
                    _ => "캡처를 시작할 수 없습니다. 대상을 확인하거나 다른 방식을 선택하세요."
                };
                if (sample.Result == CaptureResult.Gone)
                {
                    selected = null;
                    method = CaptureMethod.MonitorOptions[0];
                }
                break;
        }
        Refresh();
    }
}
