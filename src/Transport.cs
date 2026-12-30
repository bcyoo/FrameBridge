using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32.SafeHandles;

namespace FrameBridge;

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct Tile(int X, int Y, int W, int H)
{
    internal Int32Rect Rect => new(X, Y, W, H);
}

internal sealed class History : SafeHandleZeroOrMinusOneIsInvalid
{
    public History() : base(true) { }
    protected override bool ReleaseHandle() { Native.destroy_history(handle); return true; }
}

internal static class Native
{
    const string Lib = "framecore";
    [DllImport(Lib)] public static extern History start_history(int w, int h);
    [DllImport(Lib)] public static extern void destroy_history(IntPtr handle);
    [DllImport(Lib)]
    public static extern int compare_frame(History state, byte[] src, int size,
        int stride, int tile, [Out] Tile[] boxes, int capacity, [MarshalAs(UnmanagedType.I1)] bool full);
    [DllImport(Lib)] public static extern IntPtr open_desktop();
    [DllImport(Lib)] public static extern int read_desktop(IntPtr handle, byte[] dst, int size, int w, int h);
    [DllImport(Lib)] public static extern void close_desktop(IntPtr handle);
}

// An ephemeral loopback pair. Neither endpoint ever binds to a LAN interface.
internal sealed class Wire : IDisposable
{
    private readonly TcpClient sender = new(AddressFamily.InterNetwork) { NoDelay = true };
    private readonly TcpClient receiver;

    public Wire()
    {
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start(1);
        try
        {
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

    public async Task<byte[]> Transfer(byte[] packet)
    {
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
        var token = timeout.Token;
        var read = Read(receiver.GetStream(), token);
        await Task.WhenAll(read, sender.GetStream().WriteAsync(packet.AsMemory(), token).AsTask());
        return await read;
    }

    public static async Task<byte[]> Read(Stream stream, CancellationToken ct)
    {
        byte[] header = new byte[4];
        await stream.ReadExactlyAsync(header, ct);
        int length = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length is < 12 or > 4_194_304) throw new InvalidDataException("Packet length");
        byte[] payload = GC.AllocateUninitializedArray<byte>(length);
        await stream.ReadExactlyAsync(payload, ct);
        return payload;
    }

    public void Dispose() { sender.Dispose(); receiver.Dispose(); }
}

internal sealed class Encoder : IDisposable
{
    public const int W = 768, H = 432;
    private readonly History history = Native.start_history(W, H);
    private readonly Tile[] tiles = new Tile[64];

    public (byte[] Packet, Tile[] Regions, int Baseline) Encode(byte[] bgra, int seq, bool full)
    {
        int n = Native.compare_frame(history, bgra, bgra.Length, W * 4, 32, tiles, tiles.Length, full);
        if (n < 0) throw new InvalidDataException("Frame rejected");
        var bitmap = BitmapSource.Create(W, H, 96, 96, PixelFormats.Bgr32, null, bgra, W * 4);
        var all = new Tile(0, 0, W, H);
        var baseline = Jpeg(bitmap);
        var areas = tiles[..n];
        // Header, one rectangle and length field, then JPEG.
        int baselineSize = 16 + 20 + baseline.Length;
        bool key = n == 1 && areas[0] == all;
        var parts = key ? new[] { baseline } : areas.Select(t => Jpeg(new CroppedBitmap(bitmap, t.Rect))).ToArray();
        if (16 + 20 * n + parts.Sum(p => p.Length) >= baselineSize)
        {
            parts = [baseline];
            areas = [all];
            key = true;
        }
        using var stream = new MemoryStream();
        using var bw = new BinaryWriter(stream);
        bw.Write(0);
        bw.Write(seq);
        bw.Write(key ? 0 : seq - 1);
        bw.Write(parts.Length);
        for (var i = 0; i < parts.Length; ++i)
        {
            var box = areas[i];
            bw.Write(box.X); bw.Write(box.Y); bw.Write(box.W); bw.Write(box.H);
            bw.Write(parts[i].Length); bw.Write(parts[i]);
        }
        stream.Position = 0;
        bw.Write((int)stream.Length - 4);
        return (stream.ToArray(), areas, baselineSize);
    }

    private static byte[] Jpeg(BitmapSource source)
    {
        var encoder = new JpegBitmapEncoder { QualityLevel = 82 };
        encoder.Frames.Add(BitmapFrame.Create(source));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }
    public void Dispose() => history.Dispose();
}

internal sealed class Receiver
{
    public WriteableBitmap Image { get; } = new(Encoder.W, Encoder.H, 96, 96, PixelFormats.Bgr32, null);
    public int Sequence { get; private set; }
    public bool Apply(byte[] payload)
    {
        using var stream = new MemoryStream(payload);
        using var reader = new BinaryReader(stream);
        int seq = reader.ReadInt32(), basis = reader.ReadInt32(), count = reader.ReadInt32();
        if (seq <= Sequence || (basis != 0 && (basis != Sequence || seq != Sequence + 1))) return false;
        if (count is < 0 or > 64 || (basis == 0 && count != 1)) throw new InvalidDataException();
        var pending = new List<(Tile, byte[])>();
        for (int i = 0; i < count; i++)
        {
            var box = new Tile(reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32(), reader.ReadInt32());
            int length = reader.ReadInt32();
            if (box.W is < 1 or > Encoder.W || box.H is < 1 or > Encoder.H ||
                box.X < 0 || box.Y < 0 || box.X > Encoder.W - box.W || box.Y > Encoder.H - box.H ||
                (basis == 0 && box != new Tile(0, 0, Encoder.W, Encoder.H)) ||
                length <= 0 || length > stream.Length - stream.Position) throw new InvalidDataException();
            using var jpg = new MemoryStream(reader.ReadBytes(length));
            var frame = BitmapFrame.Create(jpg, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            if (frame.PixelWidth != box.W || frame.PixelHeight != box.H) throw new InvalidDataException();
            var pixels = new byte[box.W * box.H * 4];
            new FormatConvertedBitmap(frame, PixelFormats.Bgr32, null, 0).CopyPixels(pixels, box.W * 4, 0);
            pending.Add((box, pixels));
        }
        if (stream.Position != stream.Length) throw new InvalidDataException("Trailing data");
        foreach (var (box, pixels) in pending) Image.WritePixels(box.Rect, pixels, box.W * 4, 0);
        Sequence = seq;
        return true;
    }
}
