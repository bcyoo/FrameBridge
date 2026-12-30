using System.IO;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Buffers.Binary;

namespace FrameBridge;

internal static class PeerChecks
{
    public static async Task Run()
    {
        using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(20));
        var ready = new TaskCompletionSource<(string Pin, int Port)>(TaskCreationOptions.RunContinuationsAsynchronously);
        int attempts = 0;
        var ui = System.Windows.Threading.Dispatcher.CurrentDispatcher;
        MobileReceiver? receiver = null;
        DesktopStream? sender = null;
        var server = new PeerServer {
            Listening = (pin, port) => ready.TrySetResult((pin, port)),
            Approve = (_, _) => Task.FromResult(++attempts > 1),
            Connected = async session =>
            {
                if (attempts != 3) return;
                var incoming = receiver = await ui.InvokeAsync(() => new MobileReceiver(session, _ => { }));
                var outgoing = sender = new DesktopStream(session);
                session.Receive = (type, epoch, seq, bytes) =>
                {
                    if (type is PeerSession.Data or PeerSession.End)
                        return incoming.Receive(type, epoch, seq, bytes);
                    outgoing.Feedback(type, epoch, seq);
                    return Task.CompletedTask;
                };
            },
            Disconnected = async () => { if (sender != null) await sender.DisposeAsync(); }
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
                if (attempt == 3) await Video(tls, id, sender!, receiver!, stop.Token);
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

    private static async Task Video(SslStream tls, long id, DesktopStream sender, MobileReceiver receiver, CancellationToken stop)
    {
        async Task Send(int type, int direction, int epoch, int seq, ReadOnlyMemory<byte> data = default)
        {
            byte[] bytes = new byte[28];
            BinaryPrimitives.WriteInt32BigEndian(bytes, type);
            BinaryPrimitives.WriteInt64BigEndian(bytes.AsSpan(4), id);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(12), direction);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(16), epoch);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(20), seq);
            BinaryPrimitives.WriteInt32BigEndian(bytes.AsSpan(24), data.Length);
            await tls.WriteAsync(bytes, stop);
            if (!data.IsEmpty) await tls.WriteAsync(data, stop);
        }
        async Task<byte[]> Read(int type, int direction, int epoch, int seq)
        {
            byte[] header = new byte[28];
            await tls.ReadExactlyAsync(header, stop);
            int Number(int p) => BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(p));
            if (Number(0) != type || BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(4)) != id ||
                Number(12) != direction || Number(16) != epoch || Number(20) != seq)
                throw new InvalidDataException("Unexpected reply");
            PeerSession.Validate(type, direction, epoch, seq, Number(24), PeerSession.Desktop);
            byte[] body = new byte[Number(24)];
            if (body.Length != 0) await tls.ReadExactlyAsync(body, stop);
            return body;
        }

        sender.Enable(true);
        sender.Submit(Scene.Generate(1));
        var full = await Read(PeerSession.Data, PeerSession.Desktop, 1, 1);
        // Withhold the desktop ACK. Mobile must still make progress on this socket.
        await Send(PeerSession.Data, PeerSession.Mobile, 1, 1, full);
        await Read(PeerSession.Ack, PeerSession.Mobile, 1, 1);
        Check.That(receiver.Display.Sequence == 1 && sender.Accepted == 0, "independent direction acknowledgements");
        await Send(PeerSession.Ack, PeerSession.Desktop, 1, 1);
        sender.Submit(Scene.Generate(2));
        var delta = await Read(PeerSession.Data, PeerSession.Desktop, 1, 2);
        await Send(PeerSession.Data, PeerSession.Mobile, 1, 2, delta);
        await Read(PeerSession.Ack, PeerSession.Mobile, 1, 2);
        Check.That(receiver.Deltas == 1, "peer delta applied to WPF");
        await Send(PeerSession.End, PeerSession.Mobile, 2, 0);
        await Send(PeerSession.Data, PeerSession.Mobile, 1, 1, full);
        await Send(PeerSession.Data, PeerSession.Mobile, 3, 2, delta);
        await Read(PeerSession.Key, PeerSession.Mobile, 3, 2);
        Check.That(receiver.Display.Sequence == 0 && receiver.Stops == 1, "stale generation discarded, missing base requested");
        await Send(PeerSession.Key, PeerSession.Desktop, 1, 2);
        sender.Submit(Scene.Generate(3));
        var next = await Read(PeerSession.Data, PeerSession.Desktop, 1, 3);
        Check.That(BinaryPrimitives.ReadInt32LittleEndian(next.AsSpan(8)) == 0, "peer recovery starts with a full image");
        sender.Enable(false);
        await Read(PeerSession.End, PeerSession.Desktop, 2, 0);
        await Send(PeerSession.Data, PeerSession.Mobile, 3, 3, next);
        await Read(PeerSession.Ack, PeerSession.Mobile, 3, 3);
        Check.That(receiver.Display.Sequence == 3 && !sender.Enabled, "one-way stop keeps reverse video active");
    }
}
