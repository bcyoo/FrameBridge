package lab.frame;

import java.io.IOException;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;

/** The TLS reader is the sole owner until the GL thread accepts or rejects the entire frame. */
final class TileDecoder {
    private final ByteBuffer packet = ByteBuffer.allocateDirect(PeerLink.LIMIT).order(ByteOrder.LITTLE_ENDIAN);
    final ByteBuffer rgba;
    final int width, height;

    TileDecoder(PeerLink link) {
        width = link.width;
        height = link.height;
        rgba = ByteBuffer.allocateDirect(width*height*4);
    }
    final int[] boxes = new int[64 * 5];
    int count, basis;

    boolean decode(byte[] bytes, int size, int seq, int previous) throws IOException {
        if (size < 16 || size > bytes.length || size > packet.capacity()) throw new IOException("Bad size");
        packet.clear();
        packet.put(bytes, 0, size);
        packet.flip();
        if (packet.getInt() != size - 4 || packet.getInt() != seq) throw new IOException("Bad envelope");
        basis = packet.getInt();
        count = packet.getInt();
        if (basis < 0 || count < 0 || count > 64 || (basis == 0 && count != 1))
            throw new IOException("Bad JPEG count");
        if (seq <= previous || (basis != 0 && (basis != previous || seq != previous + 1))) return false;
        int start = 0;
        for (int i = 0; i < count * 5; i += 5) {
            if (packet.remaining() < 20) throw new IOException("Truncated tile");
            int x = packet.getInt(), y = packet.getInt(), w = packet.getInt(), h = packet.getInt();
            int length = packet.getInt();
            if (w <= 0 || h <= 0 || w > width || h > height ||
                    x < 0 || y < 0 || x > width-w || y > height-h ||
                    (basis == 0 && (w != width || h != height)) ||
                    length < 4 || length > packet.remaining()) throw new IOException("Invalid bounds");
            for (int j = 0; j < i; j += 5)
                if (x < boxes[j]+boxes[j+2] && x+w > boxes[j] &&
                        y < boxes[j+1]+boxes[j+3] && y+h > boxes[j+1]) throw new IOException("Overlap");
            boxes[i] = x; boxes[i+1] = y; boxes[i+2] = w; boxes[i+3] = h; boxes[i+4] = start;
            if (!NativeFrameBridge.decode(packet, packet.position(), length, rgba, start, w, h))
                throw new IOException("JPEG dimensions or data");
            start += w*h*4;
            packet.position(packet.position() + length);
        }
        if (packet.hasRemaining()) throw new IOException("Trailing bytes");
        return true;
    }
}
