using System.IO;
using System.Windows.Threading;

namespace FrameBridge;

// Decode off the Dispatcher. The borrowed transport buffer is not read after this task returns.
internal sealed class MobileReceiver(PeerSession session, Action<DecodedFrame?> changed)
{
    private readonly Dispatcher ui = Dispatcher.CurrentDispatcher;
    private readonly FrameAssembler assembler = new();
    private int generation, ended, last;
    public Receiver Display { get; } = new();
    public int Keys { get; private set; }
    public int Deltas { get; private set; }
    public int Stops { get; private set; }
    internal volatile Bench? Meter;

    public async Task Receive(int type, int epoch, int seq, ReadOnlyMemory<byte> data)
    {
        if (epoch <= ended || epoch < generation) return;
        if (type == PeerSession.End)
        {
            ended = generation = epoch;
            last = 0;
            await ui.InvokeAsync(() =>
            {
                Display.Clear();
                Stops++;
                changed(null);
            });
            return;
        }

        if (!System.Runtime.InteropServices.MemoryMarshal.TryGetArray(data, out ArraySegment<byte> raw)
            || raw.Array == null || raw.Offset != 0) throw new InvalidDataException("Unexpected buffer");
        var window = Meter;
        long begin = System.Diagnostics.Stopwatch.GetTimestamp();
        var packet = new Packet(raw.Array, raw.Count);
        if (packet.Sequence != seq) throw new InvalidDataException("Sequence mismatch");
        var decoded = assembler.Decode(packet, epoch == generation ? last : 0);
        if (decoded == null)
        {
            await session.Send(PeerSession.Key, PeerSession.Mobile, epoch, seq);
            return;
        }
        bool applied = await ui.InvokeAsync(() =>
        {
            if (session.Lifetime.IsCancellationRequested) return false;
            if (epoch != generation) Display.Clear();
            if (!Display.Apply(decoded)) return false;
            if (decoded.Basis == 0) Keys++;
            else if (decoded.Regions.Length != 0) Deltas++;
            changed(decoded);
            return true;
        }, DispatcherPriority.Normal, session.Lifetime);
        if (applied)
        {
            generation = epoch;
            last = seq;
            if (decoded.Regions.Length != 0) window?.Display(begin);
        }
        await session.Send(applied ? PeerSession.Ack : PeerSession.Key, PeerSession.Mobile, epoch, seq);
    }
}
