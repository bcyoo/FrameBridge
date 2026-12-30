package lab.frame;

import android.os.Handler;
import android.os.SystemClock;

/** Called only on the capture looper. Coalesce bursts without losing their last sample. */
final class FrameReports implements Runnable {
    private final Handler handler;
    private final Runnable publish;
    private boolean queued;
    private long next;

    FrameReports(Handler handler, Runnable publish) {
        this.handler = handler;
        this.publish = publish;
    }

    void changed() {
        if (queued) return;
        if (SystemClock.uptimeMillis() >= next) run();
        else queued = handler.postAtTime(this, next);
    }

    @Override public void run() {
        queued = false;
        next = SystemClock.uptimeMillis() + 500;
        publish.run();
    }

    void reset() {
        handler.removeCallbacks(this);
        queued = false;
        next = 0;
    }
}
