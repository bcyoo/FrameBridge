package lab.frame;

import java.nio.ByteBuffer;

/** Identical JNI tests on a desktop JVM and on ART. */
final class PlaneChecks {
    private static void require(boolean ok) {
        if (!ok) throw new AssertionError("RGBA boundary");
    }

    private static void reject(Runnable action) {
        try {
            action.run();
            throw new AssertionError("Invalid RGBA input accepted");
        } catch (IllegalArgumentException expected) { }
    }

    static void run() {
        for (int pixel : new int[]{4, 5, 8}) {
            for (int extra : new int[]{0, 1, 28}) roundTrip(pixel, extra);
        }
        transmission();
    }

    private static void transmission() {
        final int w = 768, h = 432;
        ByteBuffer source = ByteBuffer.allocateDirect(w*h*4);
        ByteBuffer stage = ByteBuffer.allocateDirect(w*h*4);
        ByteBuffer out = ByteBuffer.allocateDirect(4194308).order(java.nio.ByteOrder.LITTLE_ENDIAN);
        for (int i=0; i<w*h; ++i) source.putInt(i*4, 0xf3131aff);
        try (NativeFrameBridge engine = new NativeFrameBridge(w,h)) {
            reject(() -> engine.prepare(source,w,h,stage,ByteBuffer.allocateDirect(16),1,0));
            reject(() -> engine.prepare(source,w,h,stage,out,2,2));
            int length = engine.prepare(source,w,h,stage,out,1,0);
            require(length > 36 && out.getInt(0) == length-4 && out.getInt(8) == 0 && out.getInt(12) == 1);
            require(NativeFrameBridge.decode(out,36,length-36,stage,0,w,h));
            require((stage.get(0)&255)>210 && (stage.get(2)&255)<60);
            require(!NativeFrameBridge.decode(out,36,length-36,stage,0,w-1,h));
            engine.complete(false);
            engine.prepare(source,w,h,stage,out,2,0);
            require(out.getInt(8) == 0);
            engine.complete(true);
            source.putInt(w*h*4-4, 0x080afaff);
            engine.prepare(source,w,h,stage,out,3,2);
            require(out.getInt(8) == 2 && out.getInt(12) == 1);
            require(out.getInt(16) == w-32 && out.getInt(20) == h-16);
            engine.complete(true);
            require(engine.prepare(source,w,h,stage,out,4,3) == 16);
            engine.complete(true);
            engine.prepare(source,240,432,stage,out,5,0);
            require(stage.get(0) == 0 && (stage.get(w*2+2)&255)>210);
            engine.complete(true);
        }
    }

    private static void roundTrip(int pixel, int extra) {
        final int w = 35, h = 33, bytes = w*h*4;
        int visible = (w-1)*pixel + 4, stride = visible + extra;
        int limit = 7 + (h-1)*stride + visible;
        ByteBuffer source = ByteBuffer.allocateDirect(limit + 16);
        ByteBuffer out = ByteBuffer.allocateDirect(bytes + 23);
        source.position(7);
        source.limit(limit);
        out.position(11);
        out.limit(11 + bytes);
        int[] boxes = new int[256];
        for (int y=0; y<h; ++y) {
            for (int x=0; x<w; ++x) {
                source.putInt(7 + y*stride + x*pixel, 0x11aa00ff ^ (x << 16) ^ (y << 8));
            }
        }
        NativeFrameBridge engine = new NativeFrameBridge(w, h);
        try {
            require(engine.scanRgba(source.asReadOnlyBuffer(), stride, pixel, out, boxes) == 1);
            require(boxes[2] == w && boxes[3] == h && source.position() == 7 && out.position() == 11);
            for (int y=0; y<h; ++y)
                for (int x=0; x<w; ++x)
                    require(out.getInt(11 + (y*w + x)*4) == source.getInt(7 + y*stride + x*pixel));
            ByteBuffer guards = out.duplicate();
            guards.clear();
            require(out.get(10) == 0 && guards.get(11 + bytes) == 0);
            if (pixel > 4) source.put(7 + 4, (byte)87);
            if (extra > 0) source.put(7 + visible, (byte)41);
            require(engine.scanRgba(source, stride, pixel, out, boxes) == 0);

            source.put(limit - 1, (byte)17);
            out.limit(11 + bytes - 1);
            reject(() -> engine.scanRgba(source, stride, pixel, out, boxes));
            out.limit(11 + bytes);
            source.limit(limit - 1);
            reject(() -> engine.scanRgba(source, stride, pixel, out, boxes));
            source.limit(limit);
            reject(() -> engine.scanRgba(source, visible - 1, pixel, out, boxes));
            reject(() -> engine.scanRgba(source, stride, 3, out, boxes));
            reject(() -> engine.scanRgba(source, Integer.MAX_VALUE, Integer.MAX_VALUE, out, boxes));
            reject(() -> engine.scanRgba(source, stride, pixel, source.slice(), boxes));
            reject(() -> engine.scanRgba(source, stride, pixel, out.asReadOnlyBuffer(), boxes));
            reject(() -> engine.scanRgba(source, stride, pixel, out, new int[255]));
            reject(() -> engine.scanRgba(ByteBuffer.allocate(limit), stride, pixel, out, boxes));
            require(engine.scanRgba(source, stride, pixel, out, boxes) == 1);
            require(boxes[0] == 32 && boxes[1] == 32 && boxes[2] == 3 && boxes[3] == 1);
        } finally {
            engine.close();
            engine.close();
        }
        try {
            engine.scanRgba(source, stride, pixel, out, boxes);
            throw new AssertionError("Access after close");
        } catch (IllegalStateException expected) { }
    }
}
