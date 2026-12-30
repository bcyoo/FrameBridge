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

    public static async Task Run()
    {
        const string route = "tcp:47258";
        using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(3));
        using var add = Adb($"reverse --no-rebind {route} {route}");
        await add.WaitForExitAsync(timeout.Token);
        if (add.ExitCode != 0) throw new IOException("Use one authorized device and a free USB port.");
        try { await Probe(timeout); }
        finally
        {
            using var remove = Adb("reverse --remove " + route);
            await remove.WaitForExitAsync();
            Check.That(remove.ExitCode == 0, "removed test USB mapping");
        }
    }

    private static async Task Probe(CancellationTokenSource timeout)
    {
        var pin = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        var confirmations = Channel.CreateBounded<string>(3);
        var token = timeout.Token;
        int approvals = 0, connected = 0;
        var server = new PeerServer
        {
            Listening = (code, _) => pin.TrySetResult(code),
            Approve = async (peer, ct) =>
            {
                string actual = await confirmations.Reader.ReadAsync(ct);
                if (actual != peer.Code) return false;
                return ++approvals > 1;
            },
            Connected = peer =>
            {
                connected++;
                return Task.CompletedTask;
            },
            Disconnected = () => Task.CompletedTask
        };
        var running = Task.Run(() => server.Run(IPAddress.Loopback, token));
        try
        {
            if (await Task.WhenAny(pin.Task, running) == running) await running;
            string code = await pin.Task.WaitAsync(token);
            using var test = Adb("shell am instrument -w -r -e peer " + code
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
            Check.That(passed && connected == 2 && approvals == 3, "Android pin mismatch, decline, approval and fresh session");
        }
        finally
        {
            timeout.Cancel();
            try { await running; } catch (OperationCanceledException) { }
        }
    }
}
