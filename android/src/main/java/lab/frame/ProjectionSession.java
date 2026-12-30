package lab.frame;

import android.content.Context;
import android.graphics.PixelFormat;
import android.graphics.Point;
import android.hardware.display.DisplayManager;
import android.hardware.display.VirtualDisplay;
import android.media.ImageReader;
import android.media.projection.MediaProjection;
import android.os.Build;
import android.os.Handler;
import android.os.HandlerThread;
import android.util.Size;
import android.view.Display;
import android.view.SurfaceHolder;
import android.view.WindowManager;
import java.util.concurrent.atomic.AtomicBoolean;

/** One user grant, one virtual display. Only the capture thread touches the reader and JNI. */
final class ProjectionSession extends MediaProjection.Callback implements
        DisplayManager.DisplayListener, ImageReader.OnImageAvailableListener {
    interface Events {
        void frame(ProjectionSession sender, Stats info);
        void finished(ProjectionSession sender, int message);
    }

    static final class Stats {
        final int width, height, row, pixel, regions, generation;
        final long frames, rendered;
        Stats(RgbaFrame frame, int generation, long rendered) {
            width = frame.width;
            height = frame.height;
            row = frame.rowStride;
            pixel = frame.pixelStride;
            regions = frame.regions;
            frames = frame.count;
            this.generation = generation;
            this.rendered = rendered;
        }
    }

    private final Context context;
    private final MediaProjection projection;
    private final Events events;
    private final DisplayManager displays;
    private final HandlerThread thread = new HandlerThread("FrameBridge-Capture");
    private final PreviewRenderer renderer = new PreviewRenderer();
    private final AtomicBoolean stopping = new AtomicBoolean();
    private volatile SurfaceHolder target;
    private volatile MobileStream output;
    private Handler worker;
    private VirtualDisplay display;
    private ImageReader reader;
    private RgbaFrame frame;
    private int density, generation;
    private FrameReports reports;
    private long rendered;
    private boolean overlayVisible;

    ProjectionSession(Context context, MediaProjection projection, Events events) {
        this.context = context;
        this.projection = projection;
        this.events = events;
        displays = context.getSystemService(DisplayManager.class);
    }

    void start() {
        thread.start();
        worker = new Handler(thread.getLooper());
        reports = new FrameReports(worker, () -> {
            if (!stopping.get() && frame != null && frame.count > 0)
                events.frame(this, new Stats(frame, generation, rendered));
        });
        worker.post(() -> {
            if (stopping.get()) return;
            try {
                projection.registerCallback(this, worker);
                if (Build.VERSION.SDK_INT < 34) displays.registerDisplayListener(this, worker);
                resizeFromDisplay();
            } catch (RuntimeException | OutOfMemoryError failure) {
                stop(R.string.capture_failed);
            }
        });
    }

    void setTarget(SurfaceHolder holder) {
        target = holder;
        if (holder != null && !stopping.get()) worker.post(() -> {
            if (holder != target || stopping.get()) return;
            render();
            if (frame != null && frame.count > 0) reports.changed();
        });
    }

    void sendTo(MobileStream sender) {
        if (stopping.get()) return;
        output = sender;
        if (sender != null) worker.post(() -> {
            if (!stopping.get() && frame != null && output == sender) frame.offer(sender);
        });
    }

    void stop(int message) {
        if (!stopping.compareAndSet(false, true)) return;
        target = null;
        MobileStream current = output;
        output = null;
        if (current != null) current.enable(false);
        worker.post(() -> release(message));
    }

    @Override public void onStop() { stop(R.string.system_stop); }

    @Override public void onCapturedContentResize(int width, int height) {
        if (width > 0 && height > 0) resize(width, height);
    }

    @Override public void onDisplayChanged(int id) {
        if (id == Display.DEFAULT_DISPLAY && !stopping.get()) {
            try { resizeFromDisplay(); }
            catch (RuntimeException failure) { stop(R.string.capture_failed); }
        }
    }
    @Override public void onDisplayAdded(int id) { }
    @Override public void onDisplayRemoved(int id) {
        if (id == Display.DEFAULT_DISPLAY) stop(R.string.system_stop);
    }

    @SuppressWarnings("deprecation")
    private void resizeFromDisplay() {
        Display primary = displays.getDisplay(Display.DEFAULT_DISPLAY);
        if (primary == null) throw new IllegalStateException("Display removed");
        if (Build.VERSION.SDK_INT >= 30) {
            Context displayContext = context.createDisplayContext(primary)
                    .createWindowContext(WindowManager.LayoutParams.TYPE_APPLICATION, null);
            android.graphics.Rect bounds = displayContext.getSystemService(WindowManager.class)
                    .getMaximumWindowMetrics().getBounds();
            resize(bounds.width(), bounds.height());
        } else {
            Point p = new Point();
            primary.getRealSize(p);
            resize(p.x, p.y);
        }
    }

    static Size previewSize(int width, int height) {
        if (width < 1 || height < 1) throw new IllegalArgumentException("Empty display");
        double scale = Math.min(1.0, 1280.0 / Math.max(width, height));
        return new Size(Math.max(1, (int)Math.round(width * scale)),
                        Math.max(1, (int)Math.round(height * scale)));
    }

    private void resize(int width, int height) {
        if (stopping.get()) return;
        try {
            Size size = previewSize(width, height);
            int w = size.getWidth(), h = size.getHeight();
            int dpi = context.getResources().getConfiguration().densityDpi;
            if (frame != null && frame.width == w && frame.height == h && dpi == density) return;
            if (display != null) display.setSurface(null);
            closeReader();
            density = dpi;
            generation++;
            rendered = 0;
            overlayVisible = false;
            frame = new RgbaFrame(w, h);
            render();
            reader = ImageReader.newInstance(w, h, PixelFormat.RGBA_8888, 3);
            reader.setOnImageAvailableListener(this, worker);
            if (display == null) {
                display = projection.createVirtualDisplay("FrameBridge", w, h, dpi,
                        DisplayManager.VIRTUAL_DISPLAY_FLAG_AUTO_MIRROR, reader.getSurface(),
                        null, worker);
                if (display == null) throw new IllegalStateException("Display unavailable");
            } else {
                display.resize(w, h, dpi);
                display.setSurface(reader.getSurface());
            }
        } catch (RuntimeException | OutOfMemoryError failure) {
            stop(R.string.capture_failed);
        }
    }

    @Override public void onImageAvailable(ImageReader source) {
        if (stopping.get() || source != reader) return;
        try {
            if (!frame.readLatest(source) || stopping.get()) return;
            frame.offer(output);
            // An unchanged secure preview must not perpetually trigger more captures.
            // Paint once more after a change to clear the previous tile outlines.
            if (frame.regions != 0 || overlayVisible) render();
            reports.changed();
        } catch (RuntimeException | OutOfMemoryError failure) {
            stop(R.string.frame_failed);
        }
    }

    private void render() {
        if (stopping.get()) return;
        try {
            if (renderer.draw(target, frame)) {
                rendered++;
                overlayVisible = frame.regions != 0;
            }
        } catch (IllegalArgumentException | IllegalStateException surfaceLost) {
            // A rotating activity can lose its Surface between isValid and lockCanvas.
            // The new SurfaceHolder triggers a redraw of the most recent frame.
        }
    }

    private void closeReader() {
        reports.reset();
        try {
            if (reader != null) {
                ImageReader old = reader;
                reader = null;
                try { old.setOnImageAvailableListener(null, null); }
                finally { old.close(); }
            }
        } finally {
            if (frame != null) {
                frame.close();
                frame = null;
            }
        }
    }

    private void release(int message) {
        // A dead projection/display must not prevent returning the remaining resources.
        if (Build.VERSION.SDK_INT < 34) {
            try { displays.unregisterDisplayListener(this); }
            catch (RuntimeException ignored) { }
        }
        try { projection.unregisterCallback(this); }
        catch (RuntimeException ignored) { }
        try { if (display != null) display.release(); }
        catch (RuntimeException ignored) { }
        display = null;
        try { closeReader(); }
        catch (RuntimeException failure) { message = R.string.frame_failed; }
        finally {
            try { projection.stop(); }
            catch (RuntimeException ignored) { }
            thread.quitSafely();
            events.finished(this, message);
        }
    }
}
