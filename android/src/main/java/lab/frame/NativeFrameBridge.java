package lab.frame;

import java.nio.ByteBuffer;
import java.util.Objects;

/** One history per source. Only the calling thread may mutate the borrowed pixels during scan. */
final class NativeFrameBridge implements AutoCloseable {
    static { System.loadLibrary("framecore"); }

    private long history;
    private static native long create(int width, int height);
    private static native int regions(long handle, ByteBuffer buffer, int offset, int length,
                                      int stride, int[] boxes);
    private static native int rgba(long handle, ByteBuffer source, int offset, int length,
                                   int rowStride, int pixelStride, ByteBuffer packed,
                                   int outputOffset, int outputLength, int[] boxes);
    private static native void release(long handle);
    static native boolean decode(ByteBuffer jpeg, int offset, int length, ByteBuffer pixels,
                                 int start, int width, int height);

    NativeFrameBridge(int width, int height) {
        history = create(width, height);
        if (history == 0) throw new IllegalArgumentException("Unsupported dimensions or allocation failure");
    }

    synchronized int scan(ByteBuffer input, int stride, int[] boxes) {
        if (history == 0) throw new IllegalStateException("Frame bridge closed");
        if (!Objects.requireNonNull(input).isDirect() || Objects.requireNonNull(boxes).length < 256)
            throw new IllegalArgumentException("Expected direct pixels and space for 64 regions");
        int count = regions(history, input, input.position(), input.remaining(), stride, boxes);
        if (count < 0) throw new IllegalArgumentException("Invalid frame layout (" + count + ")");
        return count;
    }

    /** Copies visible RGBA bytes into caller-owned storage. No Image plane escapes this call. */
    synchronized int scanRgba(ByteBuffer input, int rowStride, int pixelStride,
                              ByteBuffer packed, int[] boxes) {
        if (history == 0) throw new IllegalStateException("Frame bridge closed");
        if (!Objects.requireNonNull(input).isDirect() || !Objects.requireNonNull(packed).isDirect()
                || packed.isReadOnly() || Objects.requireNonNull(boxes).length < 256)
            throw new IllegalArgumentException("Expected direct input, writable output and 64 regions");
        int count = rgba(history, input, input.position(), input.remaining(), rowStride, pixelStride,
                         packed, packed.position(), packed.remaining(), boxes);
        if (count < 0) throw new IllegalArgumentException("Invalid RGBA layout (" + count + ")");
        return count;
    }

    @Override public synchronized void close() {
        if (history == 0) return;
        release(history);
        history = 0;
    }
}
