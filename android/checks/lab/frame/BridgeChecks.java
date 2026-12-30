package lab.frame;

import java.nio.ByteBuffer;
import java.util.concurrent.CompletableFuture;

public final class BridgeChecks {
    private static void check(boolean valid) {
        if (!valid) throw new AssertionError("JNI invariant");
    }

    public static void main(String[] args) {
        ByteBuffer input = ByteBuffer.allocateDirect(8 + 2076 * 288);
        input.position(8);
        int[] boxes = new int[256];
        NativeFrameBridge bridge = new NativeFrameBridge(512, 288);
        check(bridge.scan(input, 2076, boxes) == 1 && boxes[2] == 512);
        input.put(8 + 2048, (byte)1);
        check(bridge.scan(input, 2076, boxes) == 0);
        input.put(8 + 2076 * 287 + 511 * 4, (byte)8);
        input.limit(input.capacity() - 29);
        try {
            bridge.scan(input, 2076, boxes);
            throw new AssertionError("Ignored ByteBuffer limit");
        } catch (IllegalArgumentException expected) { }
        input.limit(input.capacity() - 28);
        check(bridge.scan(input, 2076, boxes) == 1 && boxes[0] == 480 && boxes[1] == 256);
        check(input.position() == 8);
        CompletableFuture<Void> worker = CompletableFuture.runAsync(() -> {
            try {
                for (int i = 0; i < 100; i++) check(bridge.scan(input, 2076, boxes) == 0);
            } catch (IllegalStateException closed) { }
        });
        bridge.close();
        worker.join();
        bridge.close();
        try {
            bridge.scan(input, 2076, boxes);
            throw new AssertionError("Scan after close");
        } catch (IllegalStateException expected) { }
        System.out.println("PASS  Host JNI offset, limit, padding, close");
        PlaneChecks.run();
        System.out.println("PASS  RGBA pixel spacing, tail, channels, alias protection and history");
        System.out.println("PASS  Mobile JPEG channels, ticket rollback, edge delta, empty frame and aspect fit");
    }
}
