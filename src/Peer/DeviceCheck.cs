using System.Diagnostics;
using System.IO;
using System.Net;
using System.Threading.Channels;

namespace FrameBridge;

// Test-only rendezvous. No wildcard bind and no auto-approval of uncorrelated requests.
internal static class DeviceCheck
{
    private static Process Adb(string arguments)
    {
        var start = new ProcessStartInfo("adb", "-d " + arguments)
        {
            UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true
        };
        return Process.Start(start) ?? throw new IOException("Install adb.");
    }

    public static async Task Run(string mode)
    {
        const string route = "tcp:47258";
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(4));
        using var add = Adb($"reverse --no-rebind {route} {route}");
        await add.WaitForExitAsync(timeout.Token);
        if (add.ExitCode != 0) throw new IOException("Use one authorized device and a free USB port.");
        try { await Probe(timeout, mode); }
        finally
        {
            using var remove = Adb("reverse --remove " + route);
            await remove.WaitForExitAsync();
            Check.That(remove.ExitCode == 0, "removed test USB mapping");
        }
    }

    private static async Task Probe(CancellationTokenSource timeout, string mode)
    {
        var pin = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmations = Channel.CreateBounded<string>(3);
        var token = timeout.Token;
        int approvals = 0, connected = 0;
        bool duplex = mode is "duplex" or "bench";
        bool tuning = mode == "tune";
        int windows = 0, android = 0;
        var ui = System.Windows.Application.Current.Dispatcher;
        var proof = new ReportProof(mode == "duplex");
        PeerSession? active = null;
        MobileReceiver? firstMobile = null;
        DesktopStream? firstDesktop = null;
        DesktopStream? desktop = null;
        using var sampler = new System.Threading.Timer(_ => desktop?.Meter?.Sample(), null, 0, 250);
        MobileReceiver? mobile = null;
        bool colors = false;
        Task window = Task.CompletedTask;
        var server = new PeerServer
        {
            Listening = (code, _) => pin.TrySetResult(code),
            Approve = async (peer, ct) =>
            {
                string actual = await confirmations.Reader.ReadAsync(ct);
                if (actual != peer.Code) return false;
                return ++approvals > 1;
            },
            Connected = async peer =>
            {
                connected++;
                if (connected < 2) return;
                active = peer;
                if (duplex || mode == "window" || tuning)
                {
                    var sender = desktop = new DesktopStream(peer);
                    firstDesktop ??= sender;
                    peer.Receive = (type, epoch, seq, _) =>
                    {
                        sender.Feedback(type, epoch, seq);
                        return Task.CompletedTask;
                    };
                    window = System.Windows.Application.Current.Dispatcher.InvokeAsync(
                        () => TestWindow.Send(sender, peer.Lifetime)).Task.Unwrap();
                }
                if (duplex || mode == "mobile" || tuning)
                {
                    var receiver = mobile = await System.Windows.Application.Current.Dispatcher.InvokeAsync(
                        () => new MobileReceiver(peer, frame =>
                        {
                            if (frame == null) return;
                            if (duplex) { proof.Inspect(mobile!.Display.Image); return; }
                            if (frame.Basis != 0) return;
                            int red = Frame.H*77/100 * Frame.Stride + Frame.W/8 * 4;
                            int blue = Frame.H*77/100 * Frame.Stride + 7*Frame.W/8 * 4;
                            colors |= frame.Pixels[red+2] > 200 && frame.Pixels[red] < 150 &&
                                      frame.Pixels[blue] > 190 && frame.Pixels[blue+2] < 150;
                        }));
                    firstMobile ??= receiver;
                    var feedback = peer.Receive;
                    peer.Receive = (type, epoch, seq, payload) =>
                        type is PeerSession.Data or PeerSession.End ? receiver.Receive(type, epoch, seq, payload)
                            : feedback?.Invoke(type, epoch, seq, payload) ?? Task.CompletedTask;
                }
            },
            Disconnected = async () =>
            {
                if (desktop == null || active == null) return;
                active = null;
                try { await window; }
                finally { await desktop.DisposeAsync(); }
            }
        };
        var running = Task.Run(() => server.Run(IPAddress.Loopback, token));
        try
        {
            if (await Task.WhenAny(pin.Task, running) == running) await running;
            string code = await pin.Task.WaitAsync(token);
            string app = Environment.GetEnvironmentVariable("FB_DEVICE_RELEASE") == "1"
                ? "lab.frame.simulator.release" : "lab.frame.simulator";
            using var test = Adb("shell am instrument -w -r -e mode " + mode + " -e peer " + code
                + " " + app + ".test/lab.frame.DeviceChecks");
            using var close = token.Register(() => { if (!test.HasExited) test.Kill(); });
            bool passed = false;
            while (await test.StandardOutput.ReadLineAsync(token) is { } line)
            {
                if (line.StartsWith("INSTRUMENTATION_STATUS: confirm="))
                    confirmations.Writer.TryWrite(line.Split('=')[1].Trim());
                else if ((duplex || tuning) && line.StartsWith("INSTRUMENTATION_STATUS: step="))
                {
                    string step = line.Split('=')[1].Trim();
                    if ((tuning || mode == "bench") && desktop != null && mobile != null && active != null)
                    {
                        if (step is "optimized" or "reference")
                        {
                            active.Coalesce = step == "optimized";
                            desktop.Optimized = tuning || active.Coalesce;
                        }
                        if (step.StartsWith("begin-")) mobile.Meter = desktop.Meter = new Bench(step[6..]);
                        if (step == "finish" && desktop.Meter is { } meter)
                        {
                            desktop.Meter = mobile.Meter = null;
                            Console.WriteLine(meter.Summary());
                            windows++;
                        }
                    }
                    if (step is "pc-stop" or "pc-start") await ui.InvokeAsync(() => desktop?.Enable(step == "pc-start"));
                    if (step == "drop") active?.Disconnect();
                    Console.WriteLine($"step={step} WGC {desktop?.Keys}/{desktop?.Deltas} WPF {mobile?.Keys}/{mobile?.Deltas}/{mobile?.Stops} card {proof.Matched}/{proof.Portrait}/{proof.Restored}");
                    Console.Out.Flush();
                }
                else if ((tuning || mode == "bench") && line.StartsWith("INSTRUMENTATION_STATUS: metric=android,"))
                {
                    Console.WriteLine("RESULT " + line.Split('=')[1].Trim());
                    android++;
                }
                else if (line.Contains("peer=PASS")) passed = true;
                else if (line.Contains("failure=") || line.Contains("at lab.frame.")) Console.WriteLine(line);
            }
            await test.WaitForExitAsync(token);
            if (mode == "bench") Check.That(windows == 6 && android == 6, "six USB measurement windows on both devices");
            if (tuning) Check.That(windows == 4 && android == 4, "header coalescing experiment");
            if (mode == "window")
                Check.That(desktop is { Keys: >= 2, Deltas: >= 4 },
                    $"WGC to GLES · full {desktop?.Keys}, partial {desktop?.Deltas}");
            if (mode == "mobile")
                Check.That(colors && mobile is { Keys: 2, Deltas: 8, Stops: 2 },
                    $"Android RGBA to WPF · full {mobile?.Keys}, partial {mobile?.Deltas}, stops {mobile?.Stops}");
            if (duplex)
            {
                Check.That(proof.Matched && proof.Portrait && proof.Restored, "WPF test card colors, landscape / portrait / landscape");
                Check.That(firstDesktop is { Keys: >= 3, Deltas: >= 10 } && firstMobile is { Keys: >= 4, Deltas: >= 5, Stops: 1 },
                    $"Concurrent WGC {firstDesktop?.Keys}/{firstDesktop?.Deltas} and projection {firstMobile?.Keys}/{firstMobile?.Deltas}, stops {firstMobile?.Stops}");
                Check.That(desktop is { Keys: >= 1, Deltas: >= 5 } && mobile is { Keys: >= 1, Deltas: >= 4, Stops: 1 },
                    $"After link loss WGC {desktop?.Keys}/{desktop?.Deltas}, WPF {mobile?.Keys}/{mobile?.Deltas}, stops {mobile?.Stops}");
            }
            Check.That(passed && connected == (duplex ? 3 : 2) && approvals == connected+1, "Android pin mismatch, decline, approval and fresh session");
        }
        finally
        {
            timeout.Cancel();
            try { await running; } catch (OperationCanceledException) { }
        }
    }
}
