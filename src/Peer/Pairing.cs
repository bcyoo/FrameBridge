using System.Windows.Input;

namespace FrameBridge;

internal sealed partial class Workspace
{
    private CancellationTokenSource? listen;
    private Task hosting = Task.CompletedTask;
    private TaskCompletionSource<bool>? decision;
    private PeerSession? peer;
    private DesktopStream? desktop;
    private MobileReceiver? mobile;
    private string? mobileStatus;
    internal Func<bool, bool>? ExcludePreview { get; set; }
    private bool excluded;
    private string? sendFailure;
    public string PanelSource => mobileStatus == null ? "LOCAL TCP   /   JPEG   →   WriteableBitmap" : "ANDROID   /   TLS   →   WriteableBitmap";
    public string PanelInfo => mobileStatus ?? Received;
    public string SendLabel => desktop?.Enabled == true ? "송신 중지" : "PC 송신";
    public ICommand SendPc { get; private set; } = null!;
    private string pin = "";
    public PeerAddress[] Interfaces { get; private set; } = [];
    public PeerAddress SelectedInterface { get; set; } = null!;
    public string LinkStatus { get; private set; } = "USB 또는 같은 네트워크에서 연결할 주소를 선택하세요.";
    public bool CanListen => listen == null;
    public bool CanAnswer => decision != null;
    public bool Linked => peer != null;
    public string ListenLabel => listen == null ? "연결 대기" : "연결 종료";
    public ICommand Listen { get; private set; } = null!;
    public ICommand Allow { get; private set; } = null!;
    public ICommand Deny { get; private set; } = null!;

    private void SetupLink(bool preview)
    {
        Interfaces = preview ? [new(System.Net.IPAddress.Loopback, "USB · 로컬")] : PeerAddress.List();
        SelectedInterface = Interfaces[0];
        Listen = ActionCommand(() =>
        {
            if (listen != null) { listen.Cancel(); return; }
            if (closing) return;
            LinkStatus = "인증서 준비 중";
            listen = new CancellationTokenSource();
            hosting = Host(SelectedInterface, listen.Token);
        });
        Allow = ActionCommand(() => Decide(true));
        Deny = ActionCommand(() => Decide(false));
        SendPc = ActionCommand(() =>
        {
            if (desktop == null || closing) return;
            if (desktop.Enabled) { StopSending(); return; }
            if (screen && selected is { IsWindow: false })
            {
                if (ExcludePreview?.Invoke(true) != true)
                {
                    LinkStatus = sendFailure = "미리보기 제외 실패 · 모니터 대신 창을 선택하세요.";
                    return;
                }
                excluded = true;
                // Discard in-flight captures from before the affinity change.
                generation++;
                worker?.Reset();
            }
            sendFailure = null;
            desktop.Enable(true);
        });
    }

    private void StopSending()
    {
        desktop?.Enable(false);
        if (excluded) ExcludePreview?.Invoke(false);
        excluded = false;
        sendFailure = null;
    }

    private void Decide(bool accept)
    {
        decision?.TrySetResult(accept);
        decision = null;
    }

    private async Task Host(PeerAddress address, CancellationToken token)
    {
        var server = new PeerServer {
            Listening = (code, _) => dispatcher.InvokeAsync(() =>
            {
                pin = code;
                LinkStatus = $"Android에 입력할 코드   {pin}   ·   포트 {PeerServer.Port}";
                Refresh();
            }),
            Approve = async (connection, ct) =>
            {
                var choice = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
                await dispatcher.InvokeAsync(() =>
                {
                    decision = choice;
                    LinkStatus = $"태블릿 확인 번호가 {connection.Code}일 때만 승인하세요.";
                    Refresh();
                });
                return await choice.Task.WaitAsync(ct);
            },
            Connected = async connection => await dispatcher.InvokeAsync(() =>
            {
                peer = connection;
                var sender = desktop = new DesktopStream(connection);
                var incoming = mobile = new MobileReceiver(connection, frame =>
                {
                    mobileStatus = frame == null ? null :
                        $"Android   ·   프레임 {frame.Sequence}   /   영역 {frame.Regions.Length}개";
                    Refresh();
                });
                connection.Receive = (type, epoch, seq, payload) =>
                {
                    if (type is PeerSession.Data or PeerSession.End)
                        return incoming.Receive(type, epoch, seq, payload);
                    sender.Feedback(type, epoch, seq);
                    return Task.CompletedTask;
                };
                LinkStatus = "TLS 연결됨   ·   " + connection.Code;
                Refresh();
            }),
            Disconnected = async () =>
            {
                var previous = await dispatcher.InvokeAsync(() =>
                {
                    Decide(false);
                    StopSending();
                    peer = null;
                    mobile?.Display.Clear();
                    mobile = null;
                    mobileStatus = null;
                    var previous = desktop;
                    desktop = null;
                    LinkStatus = $"다시 연결하려면 Android에 입력   {pin}";
                    Refresh();
                    return previous;
                });
                if (previous != null) await previous.DisposeAsync();
            }
        };
        try { await Task.Run(() => server.Run(address.Address, token)); }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception) { LinkStatus = "연결 대기를 종료했습니다. 주소와 포트를 확인하세요."; }
        finally
        {
            if (token.IsCancellationRequested) LinkStatus = "기기 연결 종료";
            listen?.Dispose();
            listen = null;
            pin = "";
            Refresh();
        }
    }
}
