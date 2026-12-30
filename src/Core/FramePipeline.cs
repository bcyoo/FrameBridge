using System.Diagnostics;
using System.Threading.Channels;

namespace FrameBridge;

internal sealed record Capture(FrameBufferPool.Lease Lease, int Generation, bool Full,
    bool Measure, string Source, TaskCompletionSource<bool>? Completion = null)
{
    public void Release(bool applied)
    {
        Lease.Dispose();
        Completion?.TrySetResult(applied);
    }
}

internal sealed record Delivery(Capture Input, DecodedFrame Frame, int? Baseline,
    int Sent, Stopwatch Processing);

// Drop only a raw input, never a delta. The worker owns both histories and assigns wire numbers.
internal sealed class FramePipeline : IAsyncDisposable
{
    private readonly Channel<Capture> queue = Channel.CreateBounded<Capture>(
        new BoundedChannelOptions(1) {
            SingleReader = true, SingleWriter = true, FullMode = BoundedChannelFullMode.DropOldest
        }, dropped => dropped.Release(false));
    private readonly CancellationTokenSource stop = new();
    private readonly Encoder encoder = new();
    private readonly FrameAssembler assembler = new();
    private readonly Task worker;
    private int stopped;

    public FramePipeline(Func<Delivery, CancellationToken, Task<bool>> present,
        Func<int, Exception, Task> failed)
    {
        worker = Task.Run(() => Pump(present, failed, stop.Token));
    }

    public void Submit(Capture capture)
    {
        if (!queue.Writer.TryWrite(capture)) capture.Release(false);
    }

    private async Task Pump(Func<Delivery, CancellationToken, Task<bool>> present,
        Func<int, Exception, Task> failed, CancellationToken token)
    {
        Wire? wire = null;
        string? lastSource = null;
        int number = 0, confirmed = 0, generation = -1;
        try
        {
            await foreach (var input in queue.Reader.ReadAllAsync(token))
            {
                bool applied = false;
                try
                {
                    token.ThrowIfCancellationRequested();
                    var watch = Stopwatch.StartNew();
                    int seq = checked(++number);
                    bool key = input.Full || input.Generation != generation || input.Source != lastSource || seq % 100 == 0;
                    using var tx = encoder.Encode(input.Lease.Pixels, seq, key, input.Measure);
                    wire ??= new Wire();
                    var packet = await wire.Transfer(tx.Packet, token);
                    var decoded = assembler.Decode(packet, confirmed);
                    if (decoded is null) continue;
                    token.ThrowIfCancellationRequested();
                    var delivery = new Delivery(input, decoded, tx.Baseline, packet.Length, watch);
                    if (!await present(delivery, token)) continue;
                    tx.Commit();
                    confirmed = seq;
                    generation = input.Generation;
                    lastSource = input.Source;
                    applied = true;
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { break; }
                catch (Exception error)
                {
                    wire?.Dispose();
                    wire = null;
                    generation = -1;
                    input.Completion?.TrySetException(error);
                    await failed(input.Generation, error);
                }
                finally { input.Release(applied); }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        finally
        {
            queue.Writer.TryComplete();
            while (queue.Reader.TryRead(out var pending)) pending.Release(false);
            wire?.Dispose();
            encoder.Dispose();
        }
    }

    public async ValueTask DisposeAsync()
    {
        bool first = Interlocked.Exchange(ref stopped, 1) == 0;
        if (first)
        {
            queue.Writer.TryComplete();
            stop.Cancel();
        }
        try { await worker.ConfigureAwait(false); }
        finally { if (first) stop.Dispose(); }
    }
}
