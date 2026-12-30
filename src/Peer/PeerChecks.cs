using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;

namespace FrameBridge;

internal static class PeerChecks
{
    public static async Task Run()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ready = new TaskCompletionSource<(string Pin, int Port)>(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        var server = new PeerServer {
            Listening = (pin, port) => ready.TrySetResult((pin, port)),
            Approve = (_, _) => Task.FromResult(++attempts > 1),
            Connected = _ => Task.CompletedTask, Disconnected = () => Task.CompletedTask
        };
        var host = Task.Run(() => server.Run(IPAddress.Loopback, stop.Token, 0));
        try
        {
            var target = await ready.Task.WaitAsync(stop.Token);
            var ids = new HashSet<long>();
            for (int attempt = 0; attempt < 4; attempt++)
            {
                using var client = new TcpClient();
                await client.ConnectAsync(IPAddress.Loopback, target.Port, stop.Token);
                using var tls = new SslStream(client.GetStream(), false, (_, cert, _, _) =>
                    cert != null && Convert.ToHexString(SHA256.HashData(cert.GetRawCertData())).StartsWith(target.Pin, StringComparison.Ordinal));
                await tls.AuthenticateAsClientAsync("FrameBridge");
                byte[] hello = new byte[28];
                await tls.ReadExactlyAsync(hello, stop.Token);
                long id = System.Buffers.Binary.BinaryPrimitives.ReadInt64BigEndian(hello.AsSpan(8));
                if (!ids.Add(id) || !hello.SequenceEqual(PeerSession.Hello(id))) throw new InvalidDataException();
                if (attempt == 0) hello[7] = 9;
                await tls.WriteAsync(hello, stop.Token);
                byte[] reply = new byte[1];
                if (attempt == 0)
                {
                    int read;
                    try { read = await tls.ReadAsync(reply, stop.Token); }
                    catch (IOException) { read = 0; }
                    Check.That(read == 0, "incompatible version refused before approval");
                    continue;
                }
                await tls.ReadExactlyAsync(reply, stop.Token);
                if (attempt == 1) { Check.That(reply[0] == 0, "denied connection"); continue; }
                var peer = new PeerSession(tls, id, stop.Token);
                await peer.Send(PeerSession.Ping, 0, 0, 0);
                await tls.ReadExactlyAsync(hello, stop.Token);
                Check.That(reply[0] == 1 && hello[3] == PeerSession.Pong, "TLS reconnect and heartbeat");
            }
            try { PeerSession.Validate(1, 1, 1, 1, int.MaxValue, 1); throw new InvalidOperationException(); }
            catch (InvalidDataException) { Check.That(true, "oversized peer envelope rejected before allocation"); }
        }
        finally
        {
            stop.Cancel();
            try { await host; } catch (OperationCanceledException) { }
        }
    }
}
