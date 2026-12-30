package lab.frame;

import android.content.Context;
import android.opengl.GLSurfaceView;
import android.util.AttributeSet;
import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.FloatBuffer;
import java.util.concurrent.CountDownLatch;
import java.util.concurrent.TimeUnit;
import java.util.concurrent.atomic.AtomicReference;
import javax.microedition.khronos.egl.EGLConfig;
import javax.microedition.khronos.opengles.GL10;
import static android.opengl.GLES20.*;

/** GPU upload is part of the acknowledgement. Each job owns its decoder until completion. */
public final class PeerView extends GLSurfaceView implements GLSurfaceView.Renderer {
    interface Probe { void drawn(int x, int y, int w, int h, boolean full); }
    volatile Probe probe;
    volatile MobileStream.Sample meter;
    volatile int fullCount, deltaCount, stopCount;
    private volatile boolean ready;
    private volatile PeerLink current;
    private volatile int last, generation;
    private int ended;
    private int textureWidth, texture, program, vertex, left, bottom, width, height;
    private boolean valid;
    private final FloatBuffer quad = ByteBuffer.allocateDirect(32).order(ByteOrder.nativeOrder())
            .asFloatBuffer().put(new float[]{-1,-1, 1,-1, -1,1, 1,1});
    private final AtomicReference<Job> pending = new AtomicReference<>();
    private static final class Job {
        final CountDownLatch done = new CountDownLatch(1);
        final TileDecoder tiles;
        final PeerLink link;
        final int seq, epoch;
        boolean applied;
        Job(TileDecoder tiles, PeerLink link, int epoch, int seq) {
            this.tiles = tiles;
            this.link = link;
            this.epoch = epoch;
            this.seq = seq;
        }
    }

    public PeerView(Context context, AttributeSet attrs) {
        super(context, attrs);
        setSecure(true);
        setEGLContextClientVersion(2);
        setRenderer(this);
        setRenderMode(RENDERMODE_WHEN_DIRTY);
    }

    void bind(PeerLink link) {
        current = link;
        generation = last = ended = 0;
        fullCount = deltaCount = stopCount = 0;
        clear();
        if (link != null && ready) link.control(PeerLink.KEY, PeerLink.DESKTOP, 0, 0);
    }

    private void clear() {
        Job old = pending.getAndSet(null);
        if (old != null) old.done.countDown();
        queueEvent(() -> valid = false);
        requestRender();
    }

    void end(PeerLink link, int epoch) {
        if (link != current || epoch < generation) return;
        ended = generation = epoch;
        last = 0;
        clear();
        stopCount++;
    }

    void accept(PeerLink link, int epoch, int seq, TileDecoder decoder, byte[] data, int size) throws IOException {
        if (link != current || !ready || epoch <= ended || epoch < generation) {
            link.control(PeerLink.KEY, PeerLink.DESKTOP, epoch, seq);
            return;
        }
        MobileStream.Sample window = meter;
        long begin = System.nanoTime();
        int previous = epoch == generation ? last : 0;
        if (!decoder.decode(data, size, seq, previous)) {
            link.control(PeerLink.KEY, PeerLink.DESKTOP, epoch, seq);
            return;
        }
        Job job = new Job(decoder, link, epoch, seq);
        if (!pending.compareAndSet(null, job)) throw new IOException("Concurrent delivery");
        requestRender();
        try {
            if (!job.done.await(3, TimeUnit.SECONDS)) {
                pending.compareAndSet(job, null);
                throw new IOException("GL timeout");
            }
        } catch (InterruptedException interrupted) {
            Thread.currentThread().interrupt();
            throw new IOException(interrupted);
        }
        if (window != null && job.applied && decoder.count != 0) window.display(begin);
        link.control(job.applied ? PeerLink.ACK : PeerLink.KEY, PeerLink.DESKTOP, epoch, seq);
    }

    @Override public void onPause() {
        ready = false;
        clear();
        super.onPause();
    }

    private static int shader(int kind, String text) {
        int shader = glCreateShader(kind);
        glShaderSource(shader, text);
        glCompileShader(shader);
        return shader;
    }

    @Override public void onSurfaceCreated(GL10 unused, EGLConfig config) {
        ready = valid = false;
        int vs = shader(GL_VERTEX_SHADER, "attribute vec2 p; varying vec2 uv; void main(){"
                + "uv=vec2(0.5+p.x*0.5,0.5-p.y*0.5);gl_Position=vec4(p,0.,1.);}");
        int fs = shader(GL_FRAGMENT_SHADER, "precision mediump float; varying vec2 uv; uniform sampler2D tex;"
                + "void main(){gl_FragColor=texture2D(tex,uv);}");
        program = glCreateProgram();
        glAttachShader(program, vs);
        glAttachShader(program, fs);
        glLinkProgram(program);
        glDeleteShader(vs);
        glDeleteShader(fs);
        vertex = glGetAttribLocation(program, "p");
        int[] names = new int[1];
        glGenTextures(1, names, 0);
        texture = names[0];
        glBindTexture(GL_TEXTURE_2D, texture);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MIN_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_MAG_FILTER, GL_LINEAR);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_S, GL_CLAMP_TO_EDGE);
        glTexParameteri(GL_TEXTURE_2D, GL_TEXTURE_WRAP_T, GL_CLAMP_TO_EDGE);
        textureWidth = 0;
        glClearColor(.047f, .075f, .11f, 1);
    }

    @Override public void onSurfaceChanged(GL10 unused, int w, int h) {
        float scale = Math.min(w / (float)PeerLink.W, h / (float)PeerLink.H);
        width = Math.round(PeerLink.W*scale);
        height = Math.round(PeerLink.H*scale);
        left = (w-width)/2;
        bottom = (h-height)/2;
        valid = false;
        last = 0;
        ready = true;
        PeerLink link = current;
        if (link != null) link.control(PeerLink.KEY, PeerLink.DESKTOP, 0, 0);
    }

    @Override public void onDrawFrame(GL10 unused) {
        Job job = pending.getAndSet(null);
        try {
            glClear(GL_COLOR_BUFFER_BIT);
            if (job != null) {
                TileDecoder frame = job.tiles;
                if (job.link != current || !ready || job.epoch < generation ||
                        (frame.basis != 0 && (!valid || frame.basis != last || job.epoch != generation))) return;
                glBindTexture(GL_TEXTURE_2D, texture);
                if (textureWidth != frame.width) {
                    glTexImage2D(GL_TEXTURE_2D, 0, GL_RGBA, frame.width, frame.height, 0, GL_RGBA, GL_UNSIGNED_BYTE, null);
                    textureWidth = frame.width;
                }
                for (int i=0; i<frame.count*5; i+=5) {
                    int[] b = frame.boxes;
                    frame.rgba.position(b[i+4]);
                    glTexSubImage2D(GL_TEXTURE_2D, 0, b[i], b[i+1], b[i+2], b[i+3],
                            GL_RGBA, GL_UNSIGNED_BYTE, frame.rgba);
                }
                valid = true;
            }
            if (!valid || current == null) return;
            glViewport(left, bottom, width, height);
            glUseProgram(program);
            quad.position(0);
            glVertexAttribPointer(vertex, 2, GL_FLOAT, false, 0, quad);
            glEnableVertexAttribArray(vertex);
            glDrawArrays(GL_TRIANGLE_STRIP, 0, 4);
            if (glGetError() != GL_NO_ERROR) { valid = false; return; }
            if (job == null || job.link != current) return;
            generation = job.epoch;
            last = job.seq;
            job.applied = true;
            if (job.tiles.basis == 0) fullCount++;
            else if (job.tiles.count > 0) deltaCount++;
            Probe listener = probe;
            if (listener != null) listener.drawn(left, bottom, width, height, job.tiles.basis == 0);
        } finally {
            if (job != null) job.done.countDown();
        }
    }
}
