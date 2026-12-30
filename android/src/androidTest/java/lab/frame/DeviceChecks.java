package lab.frame;

import android.app.Activity;
import android.app.Instrumentation;
import android.content.Intent;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.PixelFormat;
import android.media.ImageReader;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.os.SystemClock;
import android.util.Size;
import android.view.Surface;
import android.view.View;
import java.util.concurrent.atomic.AtomicBoolean;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;

/** Only explicit duplex and bench modes open the system dialog for manual consent. */
public final class DeviceChecks extends Instrumentation {
    private Bundle options;
    @Override public void onCreate(Bundle arguments) { options = arguments; start(); }

    @Override public void onStart() {
        Bundle result = new Bundle();
        try {
            if (options != null && options.containsKey("peer")) {
                new PeerChecks(this, options).run();
                result.putString("peer", "PASS");
                finish(Activity.RESULT_OK, result);
                return;
            }
            PlaneChecks.run();
            result.putString("jni", "PASS 9 stride combinations and invalid buffers");
            require(ProjectionSession.previewSize(1440, 2304).equals(new Size(800, 1280)), "portrait");
            require(ProjectionSession.previewSize(2304, 1440).equals(new Size(1280, 800)), "landscape");
            require(ProjectionSession.previewSize(321, 211).equals(new Size(321, 211)), "no upscale");
            verifyInvalidImageReturn();
            verifyFinalReport();
            result.putString("reader", "PASS " + verifyReader(131, 75) + " / " + verifyReader(75, 131));
            verifySample();
            verifySample();
            result.putString("sample", "PASS start, pause, resume, close, restart");
            finish(Activity.RESULT_OK, result);
        } catch (Throwable failure) {
            result.putString("failure", android.util.Log.getStackTraceString(failure));
            finish(Activity.RESULT_CANCELED, result);
        }
    }

    private static void require(boolean valid, String message) {
        if (!valid) throw new AssertionError(message);
    }

    private void verifyFinalReport() throws InterruptedException {
        CountDownLatch reported = new CountDownLatch(2);
        int[] sample = {1, 0, 0};
        FrameReports reports = new FrameReports(new Handler(Looper.getMainLooper()), () -> {
            sample[1] = sample[0];
            sample[2]++;
            reported.countDown();
        });
        runOnMainSync(() -> {
            reports.changed();
            sample[0] = 2;
            reports.changed();
            sample[0] = 3;
            reports.changed(); // No subsequent frame to trigger a refresh.
        });
        require(reported.await(3, TimeUnit.SECONDS) && sample[1] == 3 && sample[2] == 2, "stale report");
        runOnMainSync(() -> {
            reports.changed();
            reports.reset();
            sample[0] = 4;
            reports.changed();
        });
        SystemClock.sleep(550);
        runOnMainSync(() -> require(sample[1] == 4 && sample[2] == 3, "old generation published"));
    }

    private static void verifyInvalidImageReturn() {
        // More failures than the reader's capacity. Every failed scan must still return its Image.
        try (ImageReader reader = ImageReader.newInstance(53, 37, PixelFormat.RGBA_8888, 3);
             RgbaFrame wrongSize = new RgbaFrame(52, 37)) {
            for (int i = 0; i < 8; ++i) {
                Surface surface = reader.getSurface();
                Canvas canvas = surface.lockCanvas(null);
                try { canvas.drawColor(Color.RED); }
                finally { surface.unlockCanvasAndPost(canvas); }
                try {
                    long timeout = SystemClock.uptimeMillis() + 2000;
                    while (!wrongSize.readLatest(reader)) {
                        require(SystemClock.uptimeMillis() < timeout, "Invalid input stalled");
                        SystemClock.sleep(2);
                    }
                    throw new AssertionError("Invalid crop accepted");
                } catch (IllegalArgumentException expected) {
                    require(wrongSize.count == 0, "Invalid input advanced history");
                }
            }
        }
    }

    private static String verifyReader(int w, int h) {
        try (ImageReader reader = ImageReader.newInstance(w, h, PixelFormat.RGBA_8888, 3);
             RgbaFrame frame = new RgbaFrame(w, h)) {
            Surface surface = reader.getSurface();
            for (int i = 0; i < 48; i++) {
                int background = Color.rgb(10 + i, 140, 211 - i);
                Canvas canvas = surface.lockCanvas(null);
                try {
                    canvas.drawColor(background);
                    canvas.clipRect(w-1, h-1, w, h);
                    canvas.drawColor(Color.rgb(232, 5, 71));
                } finally {
                    surface.unlockCanvasAndPost(canvas);
                }
                long timeout = SystemClock.uptimeMillis() + 2000;
                while (!frame.readLatest(reader)) {
                    require(SystemClock.uptimeMillis() < timeout, "ImageReader stalled");
                    SystemClock.sleep(2);
                }
                require(frame.regions == 1 && frame.boxes[2] == w && frame.boxes[3] == h, "full frame");
                require(frame.preview.getPixel(0, 0) == background, "red/blue or alpha");
                require(frame.preview.getPixel(w-2, h-1) == background, "padded last row");
                require(frame.preview.getPixel(w-1, h-1) == Color.rgb(232, 5, 71), "last pixel");
            }
            return w + "x" + h + " row=" + frame.rowStride + " pixel=" + frame.pixelStride
                    + " count=" + frame.count;
        }
    }

    private void verifySample() {
        Intent launch = new Intent(getTargetContext(), PreviewActivity.class)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_CLEAR_TASK);
        Activity activity = startActivitySync(launch);
        try {
            waitForIdleSync();
            AtomicBoolean ready = new AtomicBoolean();
            long timeout = SystemClock.uptimeMillis() + 5000;
            do {
                SystemClock.sleep(50);
                runOnMainSync(() -> ready.set(activity.findViewById(R.id.toggle).isEnabled()
                        && activity.findViewById(R.id.sample).getHeight() > 0));
            } while (!ready.get() && SystemClock.uptimeMillis() < timeout);
            runOnMainSync(() -> {
                View sample = activity.findViewById(R.id.sample);
                require(sample.isShown() && sample.getHeight() > 0, "missing sample");
                View button = activity.findViewById(R.id.toggle);
                require(button.isEnabled(), "service not bound");
                android.graphics.Rect visible = new android.graphics.Rect();
                require(button.getGlobalVisibleRect(visible) && visible.height() == button.getHeight(),
                        "capture button clipped");
                require(!activity.findViewById(R.id.screen).isShown(), "unexpected capture");
                sample.performClick();
                require(activity.getString(R.string.demo_pause).equals(sample.getContentDescription()), "pause");
                sample.performClick();
                require(activity.getString(R.string.demo_play).equals(sample.getContentDescription()), "resume");
            });
        } finally {
            runOnMainSync(activity::finishAndRemoveTask);
            waitForIdleSync();
        }
    }
}
