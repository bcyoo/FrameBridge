using System.Buffers.Binary;
using System.IO;
using System.Net.Security;

namespace FrameBridge;

// Only one reader. One write lock covers both envelope and body, including heartbeats.
internal sealed class PeerSession(SslStream stream, long id, CancellationToken lifetime)
{
    public const int Magic = 0x46423035, Version = 1, Jpeg = 0x4A504547;
    public const int Data = 1, Ack = 2, Key = 3, End = 4, Ping = 5, Pong = 6;
    public const int Desktop = 1, Mobile = 2;
    private const int Header = 28;
    private readonly SemaphoreSlim writer = new(1);
    internal volatile bool Coalesce = true;
    public long Id => id;
    public string Code => (id & 0xffffff).ToString("X6");
    public Func<int, int, int, ReadOnlyMemory<byte>, Task>? Receive { get; set; }
    public CancellationToken Lifetime => lifetime;

    internal static byte[] Hello(long session)
    {
        byte[] hello = new byte[28];
        BinaryPrimitives.WriteInt32BigEndian(hello, Magic);
        BinaryPrimitives.WriteInt32BigEndian(hello.AsSpan(4), Version);
        BinaryPrimitives.WriteInt64BigEndian(hello.AsSpan(8), session);
        BinaryPrimitives.WriteInt32BigEndian(hello.AsSpan(16), Frame.W);
        BinaryPrimitives.WriteInt32BigEndian(hello.AsSpan(20), Frame.H);
        BinaryPrimitives.WriteInt32BigEndian(hello.AsSpan(24), Jpeg);
        return hello;
    }

    internal static void Validate(int type, int direction, int generation, int seq, int size, int source)
    {
        bool valid = type switch
        {
            Data => direction == source && generation > 0 && seq > 0 && size is >= Packet.Header and <= Packet.MaxBody + 4,
            Ack => direction == 3 - source && generation > 0 && seq > 0 && size == 0,
            Key => direction == 3 - source && generation >= 0 && seq >= 0 && size == 0,
            End => direction == source && generation > 0 && seq == 0 && size == 0,
            Ping or Pong => direction == 0 && generation == 0 && seq == 0 && size == 0,
            _ => false
        };
        if (!valid) throw new InvalidDataException("Invalid peer envelope");
    }

    public async Task Send(int type, int direction, int generation, int seq, ReadOnlyMemory<byte> body = default)
    {
        Validate(type, direction, generation, seq, body.Length, Desktop);
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        limit.CancelAfter(TimeSpan.FromSeconds(5));
        byte[] header = new byte[Header];
        BinaryPrimitives.WriteInt32BigEndian(header, type);
        BinaryPrimitives.WriteInt64BigEndian(header.AsSpan(4), id);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(12), direction);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(16), generation);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(20), seq);
        BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(24), body.Length);
        await writer.WaitAsync(limit.Token).ConfigureAwait(false);
        try
        {
            // Keep the envelope with a small JPEG rather than forcing an extra TLS write.
            // A large keyframe still streams directly, without a second full image copy.
            if (Coalesce && body.Length is > 0 and <= 65508)
            {
                int length = Header + body.Length;
                var record = System.Buffers.ArrayPool<byte>.Shared.Rent(length);
                try
                {
                    header.CopyTo(record, 0);
                    body.CopyTo(record.AsMemory(Header));
                    await stream.WriteAsync(record.AsMemory(0,length), limit.Token).ConfigureAwait(false);
                }
                finally { System.Buffers.ArrayPool<byte>.Shared.Return(record, true); }
                return;
            }
            await stream.WriteAsync(header, limit.Token).ConfigureAwait(false);
            if (!body.IsEmpty) await stream.WriteAsync(body, limit.Token).ConfigureAwait(false);
        }
        catch { stream.Dispose(); throw; }
        finally { writer.Release(); }
    }

    public void Disconnect() => stream.Dispose();

    public async Task ReadLoop()
    {
        var header = new byte[Header];
        var payload = Array.Empty<byte>();
        while (true)
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
            limit.CancelAfter(TimeSpan.FromSeconds(12));
            await stream.ReadExactlyAsync(header, limit.Token);
            int type = BinaryPrimitives.ReadInt32BigEndian(header);
            if (id != BinaryPrimitives.ReadInt64BigEndian(header.AsSpan(4))) throw new InvalidDataException();
            int direction = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(12));
            int generation = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(16));
            int seq = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(20));
            int size = BinaryPrimitives.ReadInt32BigEndian(header.AsSpan(24));
            Validate(type, direction, generation, seq, size, Mobile);
            if (type == Ping) { await Send(Pong, 0, 0, 0); continue; }
            if (type == Pong) continue;
            if (size > payload.Length) payload = new byte[Packet.MaxBody + 4];
            if (size > 0) await stream.ReadExactlyAsync(payload.AsMemory(0, size), limit.Token);
            if (Receive != null) await Receive(type, generation, seq, payload.AsMemory(0, size));
            else if (type == Data) throw new InvalidDataException("No receiver");
        }
    }
}
