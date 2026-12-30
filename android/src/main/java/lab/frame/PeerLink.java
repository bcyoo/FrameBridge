package lab.frame;

import java.io.BufferedInputStream;
import java.io.BufferedOutputStream;
import java.io.DataInputStream;
import java.io.DataOutputStream;
import java.io.IOException;
import java.net.DatagramPacket;
import java.net.DatagramSocket;
import java.net.InetAddress;
import java.net.InetSocketAddress;
import java.net.Socket;
import java.nio.charset.StandardCharsets;
import java.security.MessageDigest;
import java.security.cert.CertificateException;
import java.security.cert.X509Certificate;
import java.util.Locale;
import java.util.concurrent.Executors;
import java.util.concurrent.ScheduledExecutorService;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicBoolean;
import javax.net.ssl.SSLContext;
import javax.net.ssl.SSLSocket;
import javax.net.ssl.X509TrustManager;

/** The UI never reads or writes the TLS stream. The input payload expires on return. */
final class PeerLink implements AutoCloseable {
    static final int PORT = 47258, MAGIC = 0x46423035, VERSION = 1;
    static final int W = 1280, H = 720, LIMIT = 4194308;
    static final int DATA = 1, ACK = 2, KEY = 3, END = 4, PING = 5, PONG = 6;
    static final int DESKTOP = 1, MOBILE = 2;

    interface Events {
        void status(PeerLink link, String message, boolean connected);
        void packet(PeerLink link, int type, int generation, int sequence, byte[] data, int size) throws IOException;
        void ended(PeerLink link, String message);
    }

    private final Events events;
    private final Socket transport = new Socket();
    private final AtomicBoolean closed = new AtomicBoolean();
    private final ScheduledExecutorService watchdog = Executors.newSingleThreadScheduledExecutor();
    private final ScheduledExecutorService control = Executors.newSingleThreadScheduledExecutor();
    private volatile long lastRead;
    private volatile boolean connected;
    private DataOutputStream output;
    private long id;
    int width = W, height = H;

    PeerLink(Events events) { this.events = events; }
    boolean connected() { return connected && !closed.get(); }

    static InetAddress address(String text) throws IOException {
        if (!text.matches("[0-9]{1,3}(\\.[0-9]{1,3}){3}")) throw new IOException("IPv4");
        InetAddress ip = InetAddress.getByName(text);
        if (!ip.isLoopbackAddress() && !ip.isSiteLocalAddress()) throw new IOException("Local address required");
        return ip;
    }

    static String discover() throws IOException {
        try (DatagramSocket socket = new DatagramSocket()) {
            socket.setBroadcast(true);
            socket.setSoTimeout(1800);
            byte[] query = "FB05?".getBytes(StandardCharsets.US_ASCII);
            socket.send(new DatagramPacket(query, query.length, InetAddress.getByName("255.255.255.255"), PORT));
            DatagramPacket response = new DatagramPacket(new byte[64], 64);
            socket.receive(response);
            String text = new String(response.getData(), 0, response.getLength(), StandardCharsets.US_ASCII);
            if (!text.startsWith("FB05!") || response.getPort() != PORT ||
                    !address(text.substring(5)).equals(response.getAddress())) throw new IOException("Invalid candidate");
            return text.substring(5);
        }
    }

    private static final class PinnedServer implements X509TrustManager {
        private final String pin;
        PinnedServer(String pin) { this.pin = pin; }
        public X509Certificate[] getAcceptedIssuers() { return new X509Certificate[0]; }
        public void checkClientTrusted(X509Certificate[] chain, String method) throws CertificateException {
            throw new CertificateException("Clients not accepted");
        }
        public void checkServerTrusted(X509Certificate[] chain, String method) throws CertificateException {
            if (chain == null || chain.length != 1) throw new CertificateException("Expected one certificate");
            try {
                X509Certificate leaf = chain[0];
                leaf.checkValidity();
                leaf.verify(leaf.getPublicKey());
                byte[] sha = MessageDigest.getInstance("SHA-256").digest(leaf.getEncoded());
                StringBuilder prefix = new StringBuilder();
                for (int i=0; i<8; i++) prefix.append(String.format(Locale.ROOT, "%02X", sha[i] & 255));
                if (!pin.contentEquals(prefix)) throw new CertificateException("Check the displayed code");
            } catch (java.security.GeneralSecurityException error) {
                throw new CertificateException("Untrusted peer", error);
            }
        }
    }

    void start(String host, String fingerprint) {
        new Thread(() -> run(host, fingerprint), "FrameBridge-TLS").start();
    }

    private boolean profile(int w, int h) {
        if (!(w==W && h==H || w==768 && h==432)) return false;
        width = w;
        height = h;
        return true;
    }

    private void run(String host, String fingerprint) {
        String result = "연결 주소와 PC 인증 코드를 확인하세요.";
        try {
            if (!fingerprint.matches("[a-fA-F0-9]{16}")) throw new IOException("Code length");
            SSLContext tls = SSLContext.getInstance("TLS");
            tls.init(null, new X509TrustManager[]{new PinnedServer(fingerprint.toUpperCase(Locale.ROOT))}, null);
            transport.connect(new InetSocketAddress(address(host), PORT), 5000);
            transport.setTcpNoDelay(true);
            transport.setSoTimeout(10000);
            try (SSLSocket socket = (SSLSocket)tls.getSocketFactory().createSocket(transport, host, PORT, true)) {
                socket.setEnabledProtocols(android.os.Build.VERSION.SDK_INT >= 29
                        ? new String[]{"TLSv1.3","TLSv1.2"} : new String[]{"TLSv1.2"});
                socket.startHandshake();
                DataInputStream in = new DataInputStream(new BufferedInputStream(socket.getInputStream()));
                output = new DataOutputStream(new BufferedOutputStream(socket.getOutputStream()));
                if (in.readInt() != MAGIC || in.readInt() != VERSION || (id = in.readLong()) <= 0
                        || !profile(in.readInt(), in.readInt()) || in.readInt() != 0x4A504547)
                    throw new IOException("Protocol mismatch");
                output.writeInt(MAGIC); output.writeInt(VERSION); output.writeLong(id);
                output.writeInt(width); output.writeInt(height); output.writeInt(0x4A504547); output.flush();
                String code = String.format(Locale.ROOT, "%06X", id & 0xffffff);
                result = "PC에서 거절했거나 확인 시간이 지났습니다.";
                events.status(this, "PC에서 확인 번호 " + code + " 대조 후 승인", false);
                socket.setSoTimeout(47000);
                if (in.readUnsignedByte() != 1) return;
                socket.setSoTimeout(12000);
                result = "연결 종료 · 다시 연결하면 새로 승인합니다.";
                lastRead = System.nanoTime();
                connected = true;
                watchdog.scheduleWithFixedDelay(() -> {
                    if (System.nanoTime() - lastRead > TimeUnit.SECONDS.toNanos(12)) close();
                }, 2, 2, TimeUnit.SECONDS);
                control.scheduleWithFixedDelay(() -> control(PING, 0, 0, 0), 0, 3, TimeUnit.SECONDS);
                events.status(this, "TLS 연결됨 · " + code, true);
                receive(in);
            }
        } catch (Exception failure) {
            if (closed.get()) result = "기기 연결을 종료했습니다.";
        } finally {
            close();
            events.ended(this, result);
        }
    }

    private void receive(DataInputStream in) throws IOException {
        byte[] data = new byte[0];
        while (connected()) {
            int type = in.readInt();
            if (in.readLong() != id) throw new IOException("Session mismatch");
            int direction = in.readInt(), generation = in.readInt(), seq = in.readInt(), size = in.readInt();
            if (type == PONG && direction == 0 && generation == 0 && seq == 0 && size == 0) {
                lastRead = System.nanoTime();
                continue;
            }
            boolean valid = type == DATA && direction == DESKTOP && generation > 0 && seq > 0 && size >= 16 && size <= LIMIT
                    || type == END && direction == DESKTOP && generation > 0 && seq == 0 && size == 0
                    || type == ACK && direction == MOBILE && generation > 0 && seq > 0 && size == 0
                    || type == KEY && direction == MOBILE && generation >= 0 && seq >= 0 && size == 0;
            if (!valid) throw new IOException("Invalid envelope");
            if (size > data.length) data = new byte[LIMIT];
            in.readFully(data, 0, size);
            lastRead = System.nanoTime();
            events.packet(this, type, generation, seq, data, size);
        }
    }

    synchronized void send(int type, int direction, int generation, int seq, byte[] data, int size) throws IOException {
        if (!connected()) throw new IOException("Closed");
        output.writeInt(type); output.writeLong(id); output.writeInt(direction);
        output.writeInt(generation); output.writeInt(seq); output.writeInt(size);
        if (size > 0) output.write(data, 0, size);
        output.flush();
    }

    void control(int type, int direction, int generation, int seq) {
        if (closed.get()) return;
        try {
            control.execute(() -> {
                try { send(type, direction, generation, seq, null, 0); }
                catch (IOException error) { close(); }
            });
        } catch (java.util.concurrent.RejectedExecutionException ignored) { }
    }

    @Override public void close() {
        if (!closed.compareAndSet(false, true)) return;
        connected = false;
        watchdog.shutdownNow();
        control.shutdownNow();
        try { transport.close(); } catch (IOException ignored) { }
    }
}
