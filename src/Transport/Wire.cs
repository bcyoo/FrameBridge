using System.Buffers.Binary;
using System.IO;
using System.Net;
using System.Net.Sockets;

namespace FrameBridge;

// One connection and one in-flight packet. An interrupted stream must be discarded.
internal sealed class Wire : IDisposable
{
    private readonly TcpClient sender = new(AddressFamily.InterNetwork) { NoDelay = true };
    private readonly TcpClient receiver;
    private readonly byte[] buffer = new byte[Packet.MaxBody + Packet.Prefix];

    public Wire()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        try
        {
            listener.Start(1);
            sender.Connect((IPEndPoint)listener.LocalEndpoint);
            receiver = listener.AcceptTcpClient();
            if (!Equals(receiver.Client.RemoteEndPoint, sender.Client.LocalEndPoint))
            {
                receiver.Dispose();
                throw new IOException("Unexpected peer");
            }
        }
        catch { sender.Dispose(); throw; }
    }

    public async Task<Packet> Transfer(Packet packet, CancellationToken token = default)
    {
        token.ThrowIfCancellationRequested();
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(3));
        var stream = sender.GetStream();
        var read = Read(receiver.GetStream(), buffer, deadline.Token);
        var write = stream.WriteAsync(packet.Content, deadline.Token).AsTask();
        try
        {
            await Task.WhenAll(read, write).ConfigureAwait(false);
            return await read.ConfigureAwait(false);
        }
        catch (OperationCanceledException ex) when (!token.IsCancellationRequested)
        {
            throw new TimeoutException("Local TCP timed out", ex);
        }
    }

    public static async Task<Packet> Read(Stream stream, byte[] buffer, CancellationToken ct)
    {
        await stream.ReadExactlyAsync(buffer.AsMemory(0, Packet.Prefix), ct).ConfigureAwait(false);
        int length = BinaryPrimitives.ReadInt32LittleEndian(buffer);
        if (length is < 12 or > Packet.MaxBody || length > buffer.Length - Packet.Prefix)
            throw new InvalidDataException("Invalid packet length");
        await stream.ReadExactlyAsync(buffer.AsMemory(Packet.Prefix, length), ct).ConfigureAwait(false);
        return new Packet(buffer, length + Packet.Prefix);
    }

    public void Dispose() { sender.Dispose(); receiver.Dispose(); }
}
