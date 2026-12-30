using System.Collections.Concurrent;

namespace FrameBridge;

// One buffer each for capture, the pending slot, and the worker. No fallback allocation.
internal sealed class FrameBufferPool
{
    private readonly ConcurrentStack<byte[]> available = new();
    public int Available => available.Count;

    public FrameBufferPool()
    {
        for (int i = 0; i < 3; i++) available.Push(new byte[Frame.Bytes]);
    }

    public Lease Rent() => available.TryPop(out var pixels)
        ? new Lease(this, pixels) : throw new InvalidOperationException("Frame buffer pool exhausted");

    public sealed class Lease(FrameBufferPool owner, byte[] buffer) : IDisposable
    {
        private byte[]? pixels = buffer;
        public byte[] Pixels => pixels ?? throw new ObjectDisposedException(nameof(Lease));
        public void Dispose()
        {
            var returned = Interlocked.Exchange(ref pixels, null);
            if (returned is not null) owner.available.Push(returned);
        }
    }
}
