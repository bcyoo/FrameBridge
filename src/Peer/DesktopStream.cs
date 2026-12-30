using System.Buffers;
using System.Diagnostics;
using System.IO;
using System.Threading.Channels;

namespace FrameBridge;

// The pending item is a private raw copy. A JPEG delta remains in flight until the GPU replies.
internal sealed class DesktopStream : IAsyncDisposable
{
    internal volatile Bench? Meter;
    internal volatile bool Optimized = true;
    private readonly System.Collections.Concurrent.ConcurrentQueue<byte[]> recycled = new();
    private sealed record Item(int Generation, byte[]? Pixels, long Input = 0, Bench? Window = null,
        System.Collections.Concurrent.ConcurrentQueue<byte[]>? Recycle = null)
    {
        public void Return()
        {
            if (Pixels == null) return;
            if (Recycle == null) ArrayPool<byte>.Shared.Return(Pixels, true);
            else Recycle.Enqueue(Pixels);
        }
    }

    private readonly Channel<Item> queue = Channel.CreateBounded<Item>(new BoundedChannelOptions(1)
    {
        FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true, SingleWriter = true
    }, discarded => { discarded.Window?.Discard(); discarded.Return(); });
    private sealed record Receipt(int Generation, int Sequence, TaskCompletionSource<bool> Done);
    private readonly PeerSession peer;
    private readonly CancellationTokenSource stop;
    private readonly Task worker;
    private volatile Receipt? waiting;
    private volatile int generation;
    private int needsKey = 1;
    private int accepted, keys, deltas;
    public int Accepted => Volatile.Read(ref accepted);
    public int Keys => Volatile.Read(ref keys);
    public int Deltas => Volatile.Read(ref deltas);
    public bool Enabled { get; private set; }

    public DesktopStream(PeerSession peer)
    {
        this.peer = peer;
        stop = CancellationTokenSource.CreateLinkedTokenSource(peer.Lifetime);
        worker = Task.Run(Pump);
    }

    // One producer (Dispatcher). Invalidate in-progress work before scheduling a clear.
    public void Enable(bool active)
    {
        if (Enabled == active) return;
        Enabled = active;
        generation = checked(generation + 1);
        waiting?.Done.TrySetResult(false);
        Interlocked.Exchange(ref needsKey, 1);
        if (!active) queue.Writer.TryWrite(new Item(generation, null));
    }

    public void Submit(byte[] bgra, bool full = false)
    {
        if (!Enabled || stop.IsCancellationRequested) return;
        if (full) Interlocked.Exchange(ref needsKey, 1);
        var window = Meter;
        long inputTime = window != null ? Stopwatch.GetTimestamp() : 0;
        window?.Offer();
        var pool = Optimized ? recycled : null;
        byte[] pixels = pool == null ? ArrayPool<byte>.Shared.Rent(Frame.Bytes) :
            pool.TryDequeue(out var buffer) ? buffer : new byte[Frame.Bytes];
        bgra.AsSpan(0, Frame.Bytes).CopyTo(pixels);
        var input = new Item(generation, pixels, inputTime, window, pool);
        if (!queue.Writer.TryWrite(input)) input.Return();
    }

    public void Feedback(int type, int epoch, int seq)
    {
        var pending = waiting;
        if (type == PeerSession.Key)
        {
            if (epoch != 0 && epoch != generation) return;
            Interlocked.Exchange(ref needsKey, 1);
            pending?.Done.TrySetResult(false);
        }
        else if (type == PeerSession.Ack && pending?.Generation == epoch && pending.Sequence == seq)
            pending.Done.TrySetResult(true);
    }

    private async Task Pump()
    {
        int number = 0;
        try
        {
            using var encoder = new Encoder();
            await foreach (var item in queue.Reader.ReadAllAsync(stop.Token))
            {
                try
                {
                    if (item.Generation != generation) continue;
                    if (item.Pixels == null)
                    {
                        await peer.Send(PeerSession.End, PeerSession.Desktop, item.Generation, 0);
                        continue;
                    }
                    int seq = checked(++number);
                    bool force = Interlocked.Exchange(ref needsKey, 0) != 0 || seq % 100 == 0;
                    long work = Stopwatch.GetTimestamp();
                    using var tx = encoder.Encode(item.Pixels, seq, force, false, Optimized);
                    long packed = Stopwatch.GetTimestamp();
                    var pending = new Receipt(item.Generation, seq, new(TaskCreationOptions.RunContinuationsAsynchronously));
                    waiting = pending;
                    if (item.Generation != generation) continue;
                    await peer.Send(PeerSession.Data, PeerSession.Desktop, item.Generation, seq, tx.Packet.Content);
                    bool applied = await pending.Done.Task.WaitAsync(TimeSpan.FromSeconds(6), stop.Token);
                    if (!applied || item.Generation != generation) continue;
                    tx.Commit();
                    item.Window?.Applied(item.Input, work, packed, tx.Packet.Length, tx.Regions.Length != 0);
                    Interlocked.Increment(ref accepted);
                    if (tx.Packet.Basis == 0) Interlocked.Increment(ref keys);
                    else if (tx.Regions.Length > 0) Interlocked.Increment(ref deltas);
                }
                finally { waiting = null; item.Return(); }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
        catch (Exception) { peer.Disconnect(); }
        finally
        {
            queue.Writer.TryComplete();
            while (queue.Reader.TryRead(out var item)) item.Return();
            while (recycled.TryDequeue(out var pixels)) Array.Clear(pixels);
        }
    }

    public async ValueTask DisposeAsync()
    {
        queue.Writer.TryComplete();
        stop.Cancel();
        await worker.ConfigureAwait(false);
        stop.Dispose();
    }
}
