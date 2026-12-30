package lab.frame;

import java.io.IOException;
import java.nio.ByteBuffer;
import java.util.concurrent.CompletableFuture;
import java.util.concurrent.TimeUnit;

/** One consumer, at most one pending raw frame and one outstanding JPEG ticket. */
final class MobileStream implements AutoCloseable {
    private static final class Slot {
        ByteBuffer pixels;
        int width, height, epoch;
    }
    private final PeerLink link;
    private Slot idle = new Slot(), next = new Slot();
    private boolean pending, enabled, closed, key = true;
    private int generation, lastWidth, lastHeight, endPending;
    private int waitingSeq;
    private CompletableFuture<Boolean> receipt;
    private Thread worker;
    volatile int applied, fullCount;

    MobileStream(PeerLink link) { this.link = link; }

    synchronized boolean enabled() { return enabled; }

    synchronized void enable(boolean start) {
        if (closed || enabled == start) return;
        if (start && worker == null) {
            worker = new Thread(this::pump, "FrameBridge-MobileTx");
            worker.start();
        }
        enabled = start;
        generation++;
        pending = false;
        key = true;
        lastWidth = lastHeight = 0;
        if (!start) endPending = generation;
        if (receipt != null) receipt.complete(false);
        notifyAll();
    }

    // Called while the capture thread still owns the packed RGBA copy.
    synchronized void offer(ByteBuffer source, int w, int h) {
        if (!enabled || closed) return;
        if (w < 1 || h < 1 || w > 1280 || h > 1280 || source.remaining() != w*h*4)
            throw new IllegalArgumentException("Invalid source");
        if (lastWidth != w || lastHeight != h) {
            generation++;
            key = true;
            lastWidth = w;
            lastHeight = h;
            if (receipt != null) receipt.complete(false);
        }
        if (next.pixels == null || next.pixels.capacity() < source.remaining())
            next.pixels = ByteBuffer.allocateDirect(source.remaining());
        next.pixels.clear();
        next.pixels.put(source);
        next.pixels.flip();
        next.width = w;
        next.height = h;
        next.epoch = generation;
        pending = true;
        notifyAll();
    }

    synchronized void feedback(int type, int epoch, int seq) {
        if (type == PeerLink.KEY && (epoch == 0 || epoch == generation)) {
            key = true;
            if (receipt != null) receipt.complete(false);
        } else if (type == PeerLink.ACK && generation == epoch && waitingSeq == seq && receipt != null) {
            receipt.complete(true);
        }
    }

    private void pump() {
        try (NativeFrameBridge engine = new NativeFrameBridge(PeerLink.W, PeerLink.H)) {
            ByteBuffer stage = ByteBuffer.allocateDirect(PeerLink.W*PeerLink.H*4);
            ByteBuffer packet = ByteBuffer.allocateDirect(PeerLink.LIMIT).order(java.nio.ByteOrder.LITTLE_ENDIAN);
            byte[] wire = new byte[PeerLink.LIMIT];
            int seq = 0, confirmed = 0;
            while (true) {
                Slot work;
                int end, base;
                synchronized (this) {
                    while (!closed && endPending == 0 && !pending) wait();
                    if (closed) return;
                    end = endPending;
                    endPending = 0;
                    if (end == 0) {
                        work = next;
                        next = idle;
                        idle = work;
                        pending = false;
                        seq = Math.addExact(seq, 1);
                        base = key || seq % 100 == 0 || confirmed != seq-1 ? 0 : confirmed;
                        key = false;
                    } else { work = null; base = 0; }
                }
                if (end != 0) {
                    link.send(PeerLink.END, PeerLink.MOBILE, end, 0, null, 0);
                    continue;
                }
                packet.clear();
                int length = engine.prepare(work.pixels, work.width, work.height, stage, packet, seq, base);
                boolean accepted = false;
                try {
                    CompletableFuture<Boolean> ack = new CompletableFuture<>();
                    synchronized (this) {
                        if (closed || work.epoch != generation) continue;
                        waitingSeq = seq;
                        receipt = ack;
                    }
                    boolean full = packet.getInt(8) == 0;
                    packet.get(wire, 0, length);
                    link.send(PeerLink.DATA, PeerLink.MOBILE, work.epoch, seq, wire, length);
                    boolean ok = ack.get(6, TimeUnit.SECONDS);
                    synchronized (this) {
                        accepted = ok && !closed && generation == work.epoch;
                        if (accepted) {
                            confirmed = seq;
                            applied++;
                            if (full) fullCount++;
                        }
                    }
                } finally {
                    synchronized (this) { receipt = null; }
                    engine.complete(accepted);
                }
            }
        } catch (Exception | OutOfMemoryError error) {
            link.close();
        }
    }

    @Override public synchronized void close() {
        closed = true;
        enabled = false;
        pending = false;
        if (receipt != null) receipt.complete(false);
        notifyAll();
    }
}
