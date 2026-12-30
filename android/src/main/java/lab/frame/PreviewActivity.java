package lab.frame;

import android.Manifest;
import android.app.Activity;
import android.content.ComponentName;
import android.content.Intent;
import android.content.ServiceConnection;
import android.content.pm.PackageManager;
import android.media.projection.MediaProjectionManager;
import android.os.Build;
import android.os.Bundle;
import android.os.IBinder;
import android.view.SurfaceHolder;
import android.view.SurfaceView;
import android.view.View;
import android.view.WindowInsets;
import android.widget.Button;
import android.widget.TextView;

/** Only a button press can lead to Android's projection consent dialog. */
public final class PreviewActivity extends Activity implements CaptureService.Listener,
        ServiceConnection, SurfaceHolder.Callback, PeerLink.Events {
    private volatile PeerLink link;
    private android.widget.EditText host, pin;
    private TextView linkState;
    private Button connect, sendMobile;
    private volatile MobileStream mobile;
    MobileStream sender() { return mobile; }
    private PeerView remote;
    private TileDecoder decoder;
    private static final int NOTICES = 1, PROJECTION = 2;
    private CaptureService.LocalBinder service;
    private boolean bound, active, requesting;
    private int idleMessage = R.string.ready;
    private SurfaceView screen;
    private TileSurface sample;
    private TextView mode, metrics, stride, status;
    private Button toggle;

    @Override protected void onCreate(Bundle state) {
        super.onCreate(state);
        setContentView(R.layout.preview);
        remote = findViewById(R.id.remote);
        orient(getResources().getConfiguration());
        host = findViewById(R.id.host);
        pin = findViewById(R.id.pin);
        connect = findViewById(R.id.connect);
        sendMobile = findViewById(R.id.sendMobile);
        sendMobile.setOnClickListener(v -> {
            if (service == null || mobile == null || !active) return;
            mobile.enable(!mobile.enabled());
            service.sendTo(mobile.enabled() ? mobile : null);
            updateSend();
        });
        linkState = findViewById(R.id.linkState);
        connect.setOnClickListener(v -> {
            if (link != null) { link.close(); return; }
            if (pin.length() != 16) { pin.setError(getString(R.string.pin)); return; }
            link = new PeerLink(this);
            status(link, "인증서 확인 중", false);
            link.start(host.getText().toString().trim(), pin.getText().toString());
        });
        findViewById(R.id.find).setOnClickListener(v -> {
            v.setEnabled(false);
            new Thread(() -> {
                String found;
                try { found = PeerLink.discover(); }
                catch (java.io.IOException error) { found = ""; }
                String address = found;
                runOnUiThread(() -> {
                    if (isDestroyed()) return;
                    v.setEnabled(link == null);
                    if (link != null) return;
                    if (!address.isEmpty()) host.setText(address);
                    linkState.setText(address.isEmpty() ? "찾지 못했습니다. PC 주소를 입력하세요." : "PC의 인증 코드를 확인하세요.");
                });
            }, "FrameBridge-Discovery").start();
        });
        if (state != null) requesting = state.getBoolean("requesting");
        if (Build.VERSION.SDK_INT >= 30) {
            getWindow().setDecorFitsSystemWindows(false);
            findViewById(R.id.root).setOnApplyWindowInsetsListener((view, insets) -> {
                android.graphics.Insets safe = insets.getInsets(WindowInsets.Type.systemBars()
                        | WindowInsets.Type.displayCutout());
                view.setPadding(safe.left, safe.top, safe.right, safe.bottom);
                return insets;
            });
        }
        sample = findViewById(R.id.sample);
        screen = findViewById(R.id.screen);
        // Keep this preview out of its own input, including in full-display sharing.
        screen.setSecure(true);
        screen.getHolder().addCallback(this);
        mode = findViewById(R.id.mode);
        metrics = findViewById(R.id.metrics);
        stride = findViewById(R.id.stride);
        status = findViewById(R.id.status);
        toggle = findViewById(R.id.toggle);
        toggle.setOnClickListener(v -> {
            if (service == null || requesting) return;
            if (active) {
                service.stop();
                return;
            }
            requesting = true;
            changed(false, R.string.permission, null);
            if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS)
                    != PackageManager.PERMISSION_GRANTED) {
                requestPermissions(new String[]{Manifest.permission.POST_NOTIFICATIONS}, NOTICES);
            } else askForScreen();
        });
        changed(false, idleMessage, null);
    }

    @Override protected void onSaveInstanceState(Bundle out) {
        super.onSaveInstanceState(out);
        out.putBoolean("requesting", requesting);
    }

    @Override protected void onStart() {
        super.onStart();
        bound = bindService(new Intent(this, CaptureService.class), this, BIND_AUTO_CREATE);
        if (!bound) changed(false, R.string.capture_failed, null);
    }

    @Override protected void onStop() {
        if (service != null) service.detach(this);
        service = null;
        toggle.setEnabled(false);
        if (bound) unbindService(this);
        bound = false;
        super.onStop();
    }

    @Override protected void onDestroy() {
        if (mobile != null) mobile.close();
        if (link != null) link.close();
        link = null;
        super.onDestroy();
    }

    @Override public void onConfigurationChanged(android.content.res.Configuration config) {
        super.onConfigurationChanged(config);
        orient(config);
    }

    private void orient(android.content.res.Configuration config) {
        android.widget.LinearLayout panes = findViewById(R.id.panes);
        boolean wide = config.orientation == android.content.res.Configuration.ORIENTATION_LANDSCAPE;
        panes.setOrientation(wide ? android.widget.LinearLayout.HORIZONTAL : android.widget.LinearLayout.VERTICAL);
        for (int i = 0; i < panes.getChildCount(); ++i)
            panes.getChildAt(i).setLayoutParams(new android.widget.LinearLayout.LayoutParams(
                    wide ? 0 : -1, wide ? -1 : 0, 1));
    }

    @Override protected void onPause() {
        remote.onPause();
        super.onPause();
    }

    @Override protected void onResume() {
        super.onResume();
        remote.onResume();
    }

    @Override public void status(PeerLink sender, String text, boolean approved) {
        runOnUiThread(() -> {
            if (link != sender) return;
            host.setEnabled(false);
            pin.setEnabled(false);
            findViewById(R.id.find).setEnabled(false);
            connect.setText(R.string.disconnect);
            linkState.setText(text);
            if (approved) {
                mobile = new MobileStream(sender);
                updateSend();
                pin.setVisibility(View.INVISIBLE);
                host.setVisibility(View.INVISIBLE);
                remote.bind(sender);
                remote.setVisibility(View.VISIBLE);
            }
        });
    }

    @Override public void packet(PeerLink sender, int type, int generation, int sequence,
            byte[] data, int size) throws java.io.IOException {
        if (link != sender) return;
        if (type == PeerLink.DATA) {
            if (decoder == null) decoder = new TileDecoder(sender);
            remote.accept(sender, generation, sequence, decoder, data, size);
        } else if (type == PeerLink.END) remote.end(sender, generation);
        else {
            MobileStream stream = mobile;
            if (stream != null) stream.feedback(type, generation, sequence);
        }
    }

    @Override public void ended(PeerLink sender, String message) {
        runOnUiThread(() -> {
            if (link != sender) return;
            link = null;
            if (mobile != null) mobile.close();
            mobile = null;
            if (service != null) service.sendTo(null);
            updateSend();
            remote.bind(null);
            remote.setVisibility(View.GONE);
            decoder = null;
            pin.setVisibility(View.VISIBLE);
            host.setVisibility(View.VISIBLE);
            host.setEnabled(true);
            pin.setEnabled(true);
            findViewById(R.id.find).setEnabled(true);
            connect.setText(R.string.connect);
            linkState.setText(message);
        });
    }

    @Override public void onServiceConnected(ComponentName name, IBinder binder) {
        service = (CaptureService.LocalBinder)binder;
        service.attach(this);
        if (screen.getHolder().getSurface().isValid()) service.surface(this, screen.getHolder());
    }

    @Override public void onServiceDisconnected(ComponentName name) {
        service = null;
        changed(false, R.string.system_stop, null);
    }

    @Override public void surfaceCreated(SurfaceHolder holder) {
        if (service != null) service.surface(this, holder);
    }
    @Override public void surfaceChanged(SurfaceHolder holder, int format, int width, int height) {
        if (service != null) service.surface(this, holder);
    }
    @Override public void surfaceDestroyed(SurfaceHolder holder) {
        if (service != null) service.surface(this, null);
    }

    @Override public void onRequestPermissionsResult(int code, String[] permissions, int[] results) {
        super.onRequestPermissionsResult(code, permissions, results);
        // Notification visibility is optional. It is never a grant to capture the display.
        if (code == NOTICES && requesting) askForScreen();
    }

    private void askForScreen() {
        try {
            startActivityForResult(getSystemService(MediaProjectionManager.class)
                    .createScreenCaptureIntent(), PROJECTION);
        } catch (RuntimeException failure) {
            requesting = false;
            changed(false, R.string.capture_failed, null);
        }
    }

    @Override protected void onActivityResult(int code, int result, Intent data) {
        super.onActivityResult(code, result, data);
        if (code != PROJECTION || !requesting) return;
        requesting = false;
        if (result != RESULT_OK || data == null) {
            changed(false, R.string.denied, null);
            return;
        }
        try {
            toggle.setEnabled(false);
            startForegroundService(new Intent(this, CaptureService.class).setAction(CaptureService.START)
                    .putExtra(CaptureService.GRANT, data));
        } catch (RuntimeException failure) {
            changed(false, R.string.capture_failed, null);
        }
    }

    private void updateSend() {
        sendMobile.setVisibility(mobile == null ? View.GONE : View.VISIBLE);
        sendMobile.setEnabled(active && service != null);
        sendMobile.setText(mobile != null && mobile.enabled() ? R.string.stop_mobile : R.string.send_mobile);
    }

    @Override public void changed(boolean running, int message, ProjectionSession.Stats info) {
        active = running;
        if (!active && mobile != null) mobile.enable(false);
        updateSend();
        if (running) idleMessage = R.string.ready;
        else if (message != R.string.ready) idleMessage = message;
        toggle.setEnabled(!requesting && service != null);
        toggle.setText(active ? R.string.stop : R.string.start);
        toggle.setBackgroundTintList(android.content.res.ColorStateList.valueOf(
                active ? 0xffffc663 : 0xff59e4bf));
        mode.setText(active ? R.string.capturing : R.string.sample);
        status.setText(requesting ? R.string.permission : active ? message : idleMessage);
        screen.setVisibility(active ? View.VISIBLE : View.GONE);
        sample.setVisibility(active ? View.GONE : View.VISIBLE);
        if (info == null) {
            metrics.setText(active ? "MediaProjection" : getString(R.string.sample_stats));
            stride.setText(active ? "ImageReader  ·  RGBA" : getString(R.string.strides, 2076, 4));
        } else {
            metrics.setText(getString(R.string.stats, info.width, info.height, info.frames, info.regions));
            stride.setText(getString(R.string.strides, info.row, info.pixel));
        }
    }
}
