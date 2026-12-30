using System.IO;

namespace FrameBridge;

// A single worker owns this encoder. Dispose the candidate after transport and presentation.
internal sealed class Encoder : IDisposable
{
    private readonly FrameEngineHandle history;
    private readonly Tile[] tiles = new Tile[Frame.MaxRegions];
    private readonly byte[] jpeg, fullPacket;
    private readonly byte[] deltaPacket = new byte[Packet.MaxBody + Packet.Prefix];
    private int lastAccepted;
    private bool needsKey = true;

    public Encoder()
    {
        int capacity = Native.jpeg_bound(Frame.W, Frame.H);
        if (capacity <= 0 || capacity > Packet.MaxBody - 32) throw new InvalidOperationException("JPEG capacity");
        jpeg = new byte[capacity];
        fullPacket = new byte[capacity + Packet.Header + Packet.RegionHeader];
        history = Native.start_history(Frame.W, Frame.H);
        if (history.IsInvalid)
        {
            history.Dispose();
            throw new InvalidOperationException("Could not allocate frame history");
        }
    }

    internal sealed class Candidate(Encoder owner, ulong ticket, Packet packet, Tile[] regions, int? baseline)
        : IDisposable
    {
        private int finished;
        public Packet Packet { get; } = packet;
        public Tile[] Regions { get; } = regions;
        public int? Baseline { get; } = baseline;
        public void Commit()
        {
            if (Interlocked.Exchange(ref finished, 1) != 0)
                throw new InvalidOperationException("Candidate already finished");
            owner.Finish(ticket, Packet.Sequence);
        }
        public void Dispose()
        {
            if (Interlocked.Exchange(ref finished, 1) == 0) owner.Finish(ticket, 0);
        }
    }

    private void Finish(ulong ticket, int accepted)
    {
        if (Native.finish_frame(history, ticket, accepted != 0) != 0)
            throw new InvalidOperationException("Expired frame ticket");
        needsKey = accepted == 0;
        if (accepted != 0) lastAccepted = accepted;
    }

    public Candidate Encode(byte[] bgra, int sequence, bool full, bool measure = true, bool optimized = true)
    {
        if (sequence <= lastAccepted) throw new ArgumentOutOfRangeException(nameof(sequence));
        bool reset = full || needsKey || sequence != lastAccepted + 1;
        int count = Native.prepare_frame_mode(history, bgra, bgra.Length, Frame.Stride, Frame.TileSize,
            tiles, tiles.Length, reset, out ulong ticket, optimized);
        if (count < 0) throw new InvalidDataException($"Frame rejected ({count})");
        try
        {
            bool key = count == 1 && tiles[0] == Frame.Whole;
            Packet? reference = key || measure ? Pack(bgra, sequence, 0, [Frame.Whole], fullPacket) : null;
            if (!key)
            {
                var regions = tiles[..count];
                var delta = Pack(bgra, sequence, lastAccepted, regions, deltaPacket);
                if (reference is null || delta.Length < reference.Value.Length)
                    return new(this, ticket, delta, regions, reference?.Length);
            }
            var result = reference ?? throw new InvalidOperationException("Missing key frame");
            return new(this, ticket, result, [Frame.Whole], measure ? result.Length : null);
        }
        catch
        {
            Finish(ticket, 0);
            throw;
        }
    }

    private Packet Pack(byte[] pixels, int seq, int basis, ReadOnlySpan<Tile> boxes, byte[] target)
    {
        Packet.Write(target, 4, seq);
        Packet.Write(target, 8, basis);
        Packet.Write(target, 12, boxes.Length);
        int pos = Packet.Header;
        foreach (var box in boxes)
        {
            int n = Native.encode_bgra(pixels, pixels.Length, box.Offset, Frame.Stride,
                box.W, box.H, jpeg, jpeg.Length);
            if (n <= 0 || n > target.Length - pos - Packet.RegionHeader)
                throw new InvalidDataException("JPEG encoding failed or packet too large");
            Packet.Write(target, pos, box.X);
            Packet.Write(target, pos + 4, box.Y);
            Packet.Write(target, pos + 8, box.W);
            Packet.Write(target, pos + 12, box.H);
            Packet.Write(target, pos + 16, n);
            pos += Packet.RegionHeader;
            jpeg.AsSpan(0, n).CopyTo(target.AsSpan(pos));
            pos += n;
        }
        Packet.Write(target, 0, pos - Packet.Prefix);
        return new Packet(target, pos);
    }

    public void Dispose() => history.Dispose();
}
