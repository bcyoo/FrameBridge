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
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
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
        DesktopStream? desktop = null;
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
                if (connected == 2 && mode == "window")
                {
                    var sender = desktop = new DesktopStream(peer);
                    peer.Receive = (type, epoch, seq, _) =>
                    {
                        sender.Feedback(type, epoch, seq);
                        return Task.CompletedTask;
                    };
                    window = System.Windows.Application.Current.Dispatcher.InvokeAsync(
                        () => TestWindow.Send(sender, peer.Lifetime)).Task.Unwrap();
                }
                if (connected == 2 && mode == "mobile")
                {
                    var receiver = mobile = await System.Windows.Application.Current.Dispatcher.InvokeAsync(
                        () => new MobileReceiver(peer, frame =>
                        {
                            if (frame == null || frame.Basis != 0) return;
                            int red = 330 * Frame.Stride + 100 * 4;
                            int blue = 330 * Frame.Stride + 650 * 4;
                            colors |= frame.Pixels[red+2] > 200 && frame.Pixels[red] < 150 &&
                                      frame.Pixels[blue] > 190 && frame.Pixels[blue+2] < 150;
                        }));
                    peer.Receive = receiver.Receive;
                }
            },
            Disconnected = async () =>
            {
                if (desktop == null) return;
                try { await window; }
                finally { await desktop.DisposeAsync(); }
            }
        };
        var running = Task.Run(() => server.Run(IPAddress.Loopback, token));
        try
        {
            if (await Task.WhenAny(pin.Task, running) == running) await running;
            string code = await pin.Task.WaitAsync(token);
            using var test = Adb("shell am instrument -w -r -e mode " + mode + " -e peer " + code
                + " lab.frame.simulator.test/lab.frame.DeviceChecks");
            using var close = token.Register(() => { if (!test.HasExited) test.Kill(); });
            bool passed = false;
            while (await test.StandardOutput.ReadLineAsync(token) is { } line)
            {
                if (line.StartsWith("INSTRUMENTATION_STATUS: confirm="))
                    confirmations.Writer.TryWrite(line.Split('=')[1].Trim());
                else if (line.Contains("peer=PASS")) passed = true;
                else if (line.Contains("failure=") || line.Contains("at lab.frame.")) Console.WriteLine(line);
            }
            await test.WaitForExitAsync(token);
            if (mode == "window")
                Check.That(desktop is { Keys: >= 2, Deltas: >= 4 },
                    $"WGC to GLES · full {desktop?.Keys}, partial {desktop?.Deltas}");
            if (mode == "mobile")
                Check.That(colors && mobile is { Keys: 2, Deltas: 8, Stops: 2 },
                    $"Android RGBA to WPF · full {mobile?.Keys}, partial {mobile?.Deltas}, stops {mobile?.Stops}");
            Check.That(passed && connected == 2 && approvals == 3, "Android pin mismatch, decline, approval and fresh session");
        }
        finally
        {
            timeout.Cancel();
            try { await running; } catch (OperationCanceledException) { }
        }
    }
}
