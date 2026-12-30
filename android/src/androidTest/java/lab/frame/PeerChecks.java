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
            SystemClock.sleep(400);
        } finally {
            test.runOnMainSync(activity::finishAndRemoveTask);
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
