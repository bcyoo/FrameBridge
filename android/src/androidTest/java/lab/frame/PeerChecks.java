package lab.frame;

import android.app.Instrumentation;
import android.content.Intent;
import android.os.Bundle;
import android.os.SystemClock;
import android.widget.TextView;
import java.util.concurrent.atomic.AtomicReference;
import java.util.function.BooleanSupplier;

/** Invoked only from --device-check over an explicitly selected USB connection. */
final class PeerChecks {
    final Instrumentation test;
    final Bundle options;
    PreviewActivity activity;
    PeerChecks(Instrumentation test, Bundle options) { this.test = test; this.options = options; }

    void run() throws Exception {
        Intent launch = new Intent(test.getTargetContext(), PreviewActivity.class)
                .addFlags(Intent.FLAG_ACTIVITY_NEW_TASK | Intent.FLAG_ACTIVITY_CLEAR_TASK);
        activity = (PreviewActivity)test.startActivitySync(launch);
        try {
            String pin = options.getString("peer");
            connect((pin.startsWith("A") ? "B" : "A") + pin.substring(1));
            await(() -> label(R.id.linkState).contains("인증 코드"), 12000, "Wrong certificate");
            connect(pin);
            confirm();
            await(() -> label(R.id.linkState).contains("거절"), 8000, "Decline");
            connect(pin);
            confirm();
            await(() -> label(R.id.linkState).startsWith("TLS"), 8000, "Accept");
            test.runOnMainSync(() -> activity.findViewById(R.id.connect).performClick());
            await(() -> label(R.id.connect).equals(activity.getString(R.string.connect)), 6000, "Close");
            connect(pin);
            confirm();
            await(() -> label(R.id.linkState).startsWith("TLS"), 8000, "Reconnect");
            if ("window".equals(options.getString("mode"))) verifyWindow();
            else if ("mobile".equals(options.getString("mode"))) verifyMobile();
            else SystemClock.sleep(400);
        } finally {
            test.runOnMainSync(activity::finishAndRemoveTask);
        }
    }

    private void verifyMobile() throws Exception {
        MobileStream stream = activity.sender();
        TestCard card = new TestCard(activity);
        android.graphics.Bitmap bitmap = android.graphics.Bitmap.createBitmap(768,432,android.graphics.Bitmap.Config.ARGB_8888);
        android.graphics.Canvas canvas = new android.graphics.Canvas(bitmap);
        java.nio.ByteBuffer pixels = java.nio.ByteBuffer.allocateDirect(768*432*4);
        try {
            for (int i=0; i<10; ++i) {
                if (i == 0 || i == 5) stream.enable(true);
                card.paint(canvas, i);
                pixels.clear();
                bitmap.copyPixelsToBuffer(pixels);
                pixels.flip();
                int before = stream.applied;
                stream.offer(pixels, 768, 432);
                await(() -> stream.applied > before, 4500, "Windows frame acknowledgement");
                if (i == 4) {
                    stream.enable(false);
                    SystemClock.sleep(200);
                }
            }
            if (stream.fullCount != 2) throw new AssertionError("Expected two keyframes");
        } finally {
            stream.enable(false);
            bitmap.recycle();
        }
        SystemClock.sleep(250);
    }

    private void verifyWindow() throws Exception {
        PeerView view = activity.findViewById(R.id.remote);
        await(() -> view.deltaCount >= 5, 12000, "Missing OpenGL deltas");
        int before = view.fullCount;
        test.runOnMainSync(() -> view.setVisibility(android.view.View.GONE));
        SystemClock.sleep(450);
        test.runOnMainSync(() -> view.setVisibility(android.view.View.VISIBLE));
        await(() -> view.fullCount > before, 8000, "New surface missing keyframe");
        AtomicReference<android.graphics.Bitmap> output = new AtomicReference<>();
        view.probe = (x,y,w,h,full) -> {
            if (full || w < 100 || h < 80 || output.get() != null) return;
            java.nio.ByteBuffer bytes = java.nio.ByteBuffer.allocateDirect(w*h*4);
            android.opengl.GLES20.glReadPixels(x,y,w,h,android.opengl.GLES20.GL_RGBA,
                    android.opengl.GLES20.GL_UNSIGNED_BYTE,bytes);
            int[] rgb = new int[w*h];
            for (int row=0; row<h; row++) for (int col=0; col<w; col++) {
                int i = 4*((h-1-row)*w + col);
                rgb[row*w+col] = android.graphics.Color.rgb(bytes.get(i)&255, bytes.get(i+1)&255, bytes.get(i+2)&255);
            }
            int red = rgb[(h*77/100)*w+w/8], blue = rgb[(h*77/100)*w+7*w/8];
            if (android.graphics.Color.red(red) < 200 || android.graphics.Color.blue(red) > 155
                    || android.graphics.Color.blue(blue) < 190 || android.graphics.Color.red(blue) > 155) return;
            output.set(android.graphics.Bitmap.createBitmap(rgb, w, h, android.graphics.Bitmap.Config.ARGB_8888));
        };
        await(() -> output.get() != null, 6000, "GL color or orientation");
        view.probe = null;
        try (java.io.FileOutputStream stream = new java.io.FileOutputStream(
                new java.io.File(activity.getCacheDir(), "window-test.png"))) {
            if (!output.get().compress(android.graphics.Bitmap.CompressFormat.PNG, 100, stream))
                throw new AssertionError("PNG");
        }
    }

    private void connect(String pin) {
        test.runOnMainSync(() -> {
            ((TextView)activity.findViewById(R.id.pin)).setText(pin);
            activity.findViewById(R.id.connect).performClick();
        });
    }

    private void confirm() {
        await(() -> label(R.id.linkState).startsWith("PC에서 확인 번호"), 10000, "Confirmation");
        String[] parts = label(R.id.linkState).split(" ");
        Bundle status = new Bundle();
        status.putString("confirm", parts[3]);
        test.sendStatus(1, status);
    }

    String label(int view) {
        AtomicReference<String> text = new AtomicReference<>();
        test.runOnMainSync(() -> text.set(((TextView)activity.findViewById(view)).getText().toString()));
        return text.get();
    }

    static void await(BooleanSupplier done, long ms, String step) {
        long until = SystemClock.uptimeMillis() + ms;
        while (!done.getAsBoolean()) {
            if (SystemClock.uptimeMillis() >= until) throw new AssertionError(step);
            SystemClock.sleep(50);
        }
    }
}
