package lab.frame;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.app.PendingIntent;
import android.app.Service;
import android.content.Intent;
import android.content.pm.ServiceInfo;
import android.media.projection.MediaProjection;
import android.media.projection.MediaProjectionManager;
import android.os.Binder;
import android.os.Build;
import android.os.Handler;
import android.os.IBinder;
import android.os.Looper;
import android.view.SurfaceHolder;
import java.io.FileDescriptor;
import java.io.PrintWriter;

/** Bound for UI updates, started only for an explicitly approved projection. */
public final class CaptureService extends Service implements ProjectionSession.Events {
    static final String START = "lab.frame.START";
    private static final String STOP = "lab.frame.STOP";
    static final String GRANT = "grant";
    private static final String CHANNEL = "projection";
    private static final int NOTIFICATION_ID = 4;

    interface Listener {
        void changed(boolean active, int message, ProjectionSession.Stats stats);
    }

    final class LocalBinder extends Binder {
        void attach(Listener ui) {
            listener = ui;
            publish();
        }

        void surface(Listener ui, SurfaceHolder holder) {
            if (listener != ui) return;
            target = holder;
            if (session != null) session.setTarget(holder);
        }

        void detach(Listener ui) {
            if (listener != ui) return;
            surface(ui, null);
            listener = null;
        }

        void stop() { requestStop(); }
        void sendTo(MobileStream stream) {
            if (session != null) session.sendTo(stream);
        }
    }

    private final Handler main = new Handler(Looper.getMainLooper());
    private final LocalBinder binder = new LocalBinder();
    private Listener listener;
    private SurfaceHolder target;
    private ProjectionSession session;
    private ProjectionSession.Stats stats;
    private int message = R.string.ready;

    @Override public IBinder onBind(Intent intent) { return binder; }

    @Override public int onStartCommand(Intent intent, int flags, int startId) {
        if (intent == null || !START.equals(intent.getAction())) {
            if (session == null) stopSelf(startId);
            else if (intent != null && STOP.equals(intent.getAction())) requestStop();
            return START_NOT_STICKY;
        }
        if (session != null) return START_NOT_STICKY;
        MediaProjection projection = null;
        try {
            Intent grant = Build.VERSION.SDK_INT >= 33
                    ? intent.getParcelableExtra(GRANT, Intent.class) : intent.getParcelableExtra(GRANT);
            intent.removeExtra(GRANT);
            if (grant == null) throw new IllegalArgumentException("Missing consent");
            Notification notice = notification();
            if (Build.VERSION.SDK_INT >= 29) {
                startForeground(NOTIFICATION_ID, notice, ServiceInfo.FOREGROUND_SERVICE_TYPE_MEDIA_PROJECTION);
            } else {
                startForeground(NOTIFICATION_ID, notice);
            }
            projection = getSystemService(MediaProjectionManager.class)
                    .getMediaProjection(android.app.Activity.RESULT_OK, grant);
            if (projection == null) throw new IllegalStateException("Missing projection");
            session = new ProjectionSession(this, projection, this);
            session.start();
            session.setTarget(target);
            message = R.string.starting;
        } catch (RuntimeException | OutOfMemoryError failure) {
            if (projection != null) {
                try { projection.stop(); }
                catch (RuntimeException ignored) { }
            }
            session = null;
            message = R.string.capture_failed;
            stopForeground(STOP_FOREGROUND_REMOVE);
            stopSelf(startId);
        }
        publish();
        return START_NOT_STICKY;
    }

    private Notification notification() {
        NotificationManager manager = getSystemService(NotificationManager.class);
        manager.createNotificationChannel(new NotificationChannel(CHANNEL,
                getString(R.string.channel), NotificationManager.IMPORTANCE_LOW));
        PendingIntent open = PendingIntent.getActivity(this, 0,
                new Intent(this, PreviewActivity.class).addFlags(Intent.FLAG_ACTIVITY_SINGLE_TOP),
                PendingIntent.FLAG_IMMUTABLE);
        PendingIntent stop = PendingIntent.getService(this, 1,
                new Intent(this, CaptureService.class).setAction(STOP), PendingIntent.FLAG_IMMUTABLE);
        Notification.Builder builder = new Notification.Builder(this, CHANNEL)
                .setContentTitle(getString(R.string.notice_title))
                .setContentText(getString(R.string.local_only))
                .setSmallIcon(R.drawable.ic_capture)
                .setContentIntent(open)
                .setOnlyAlertOnce(true)
                .setOngoing(true)
                .addAction(new Notification.Action.Builder(
                        android.graphics.drawable.Icon.createWithResource(this, R.drawable.ic_capture),
                        getString(R.string.stop), stop).build());
        if (Build.VERSION.SDK_INT >= 31)
            builder.setForegroundServiceBehavior(Notification.FOREGROUND_SERVICE_IMMEDIATE);
        return builder.build();
    }

    private void requestStop() {
        if (session != null) session.stop(R.string.stopped);
    }

    private void publish() {
        if (listener != null) listener.changed(session != null, message, stats);
    }

    @Override public void frame(ProjectionSession sender, ProjectionSession.Stats info) {
        main.post(() -> {
            if (session != sender) return;
            stats = info;
            message = R.string.live;
            publish();
        });
    }

    @Override public void finished(ProjectionSession sender, int reason) {
        main.post(() -> {
            if (session != sender) return;
            session = null;
            stats = null;
            message = reason;
            stopForeground(STOP_FOREGROUND_REMOVE);
            stopSelf();
            publish();
        });
    }

    @Override public void onTaskRemoved(Intent root) { requestStop(); }

    @Override public void onDestroy() {
        listener = null;
        target = null;
        requestStop();
        session = null;
        super.onDestroy();
    }

    @Override protected void dump(FileDescriptor fd, PrintWriter writer, String[] args) {
        writer.println("FrameBridge active=" + (session != null) + " attached=" + (target != null));
        if (stats != null) writer.println("generation=" + stats.generation + " frames=" + stats.frames
                + " size=" + stats.width + "x" + stats.height + " row=" + stats.row
                + " pixel=" + stats.pixel + " regions=" + stats.regions + " rendered=" + stats.rendered);
    }
}
