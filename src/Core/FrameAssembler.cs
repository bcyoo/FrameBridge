using System.IO;

namespace FrameBridge;

// The UI never sees partially decoded pixels. Only listed regions are valid in the staging buffer.
internal sealed record DecodedFrame(int Sequence, int Basis, Tile[] Regions, byte[] Pixels);

internal sealed class FrameAssembler
{
    private readonly byte[] staging = new byte[Frame.Bytes];

    public DecodedFrame? Decode(Packet packet, int previous)
    {
        if (packet.Length < Packet.Header || packet.Length > Packet.MaxBody + Packet.Prefix ||
            packet.Length > packet.Bytes.Length || packet.Read(0) != packet.Length - Packet.Prefix)
            throw new InvalidDataException("Invalid packet envelope");
        int seq = packet.Sequence, basis = packet.Basis, count = packet.Read(12);
        if (seq <= previous || (basis != 0 && (basis != previous || seq != previous + 1))) return null;
        if (count is < 0 or > Frame.MaxRegions || (basis == 0 && count != 1))
            throw new InvalidDataException("Invalid region count");

        int pos = Packet.Header;
        var boxes = new Tile[count];
        for (int i = 0; i < count; i++)
        {
            var box = new Tile(packet.Read(pos), packet.Read(pos + 4), packet.Read(pos + 8), packet.Read(pos + 12));
            int length = packet.Read(pos + 16);
            pos += Packet.RegionHeader;
            if (!box.Valid || (basis == 0 && box != Frame.Whole) || length <= 0 || length > packet.Length - pos)
                throw new InvalidDataException("Invalid region bounds");
            for (int k = 0; k < i; k++)
                if (box.Intersects(boxes[k])) throw new InvalidDataException("Overlapping regions");
            if (Native.decode_bgra(packet.Bytes, packet.Length, pos, length, staging,
                    staging.Length, box.Offset, Frame.Stride, box.W, box.H) != 0)
                throw new InvalidDataException("Invalid JPEG dimensions or data");
            boxes[i] = box;
            pos += length;
        }
        if (pos != packet.Length) throw new InvalidDataException("Unexpected trailing bytes");
        return new DecodedFrame(seq, basis, boxes, staging);
    }
}
