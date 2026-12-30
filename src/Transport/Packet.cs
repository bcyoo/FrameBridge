using System.Buffers.Binary;
using System.IO;

namespace FrameBridge;

// Borrowed storage. A packet must be consumed before its producer is called again.
internal readonly record struct Packet(byte[] Bytes, int Length)
{
    internal const int Prefix = 4, Header = 16, RegionHeader = 20, MaxBody = 4 * 1024 * 1024;
    public ReadOnlyMemory<byte> Content => Bytes.AsMemory(0, Length);
    public int Sequence => Read(4);
    public int Basis => Read(8);
    public int Read(int offset)
    {
        if (offset < 0 || offset > Length - sizeof(int)) throw new InvalidDataException("Truncated integer");
        return BinaryPrimitives.ReadInt32LittleEndian(Bytes.AsSpan(offset));
    }
    internal static void Write(byte[] dst, int offset, int value) =>
        BinaryPrimitives.WriteInt32LittleEndian(dst.AsSpan(offset), value);
}
