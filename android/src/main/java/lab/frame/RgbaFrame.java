package lab.frame;

import android.graphics.Bitmap;
import android.graphics.PixelFormat;
import android.graphics.Rect;
import android.media.Image;
import android.media.ImageReader;
import java.nio.ByteBuffer;

/** Owned by the projection looper. All fields other than the Image outlive one callback. */
final class RgbaFrame implements AutoCloseable {
    final int width, height;
    final int[] boxes = new int[64 * 4];
    final Bitmap preview;
    private final ByteBuffer packed;
    private final NativeFrameBridge engine;
    int rowStride, pixelStride, regions;
    long count;

    RgbaFrame(int width, int height) {
        if (width <= 0 || height <= 0 || width > 1280 || height > 1280)
            throw new IllegalArgumentException("Invalid capture dimensions");
        this.width = width;
        this.height = height;
        packed = ByteBuffer.allocateDirect(width * height * 4);
        preview = Bitmap.createBitmap(width, height, Bitmap.Config.ARGB_8888);
        preview.setHasAlpha(false);
        engine = new NativeFrameBridge(width, height);
    }

    boolean readLatest(ImageReader reader) {
        try (Image image = reader.acquireLatestImage()) {
            if (image == null) return false;
            Rect crop = image.getCropRect();
            Image.Plane[] planes = image.getPlanes();
            if (image.getFormat() != PixelFormat.RGBA_8888 || planes.length != 1
                    || crop.width() != width || crop.height() != height || crop.left < 0 || crop.top < 0
                    || crop.right > image.getWidth() || crop.bottom > image.getHeight())
                throw new IllegalArgumentException("Unexpected RGBA plane");
            Image.Plane plane = planes[0];
            rowStride = plane.getRowStride();
            pixelStride = plane.getPixelStride();
            ByteBuffer source = plane.getBuffer().duplicate();
            long offset = (long)crop.top * rowStride + (long)crop.left * pixelStride;
            if (pixelStride < 4 || rowStride < (long)(crop.right-1) * pixelStride + 4
                    || offset < 0 || offset >= source.remaining())
                throw new IllegalArgumentException("Invalid crop or strides");
            source.position(source.position() + (int)offset);
            packed.clear();
            regions = engine.scanRgba(source, rowStride, pixelStride, packed, boxes);
        }
        // The Image has been returned. A Surface/Bitmap never borrows a plane's address.
        if (count == 0 && (regions != 1 || boxes[0] != 0 || boxes[1] != 0
                || boxes[2] != width || boxes[3] != height))
            throw new IllegalStateException("New generation must start with a full image");
        if (regions != 0) preview.copyPixelsFromBuffer(packed);
        count++;
        return true;
    }

    void offer(MobileStream stream) {
        if (count == 0 || stream == null || !stream.needsImage(width,height,regions != 0)) return;
        ByteBuffer copy = packed.duplicate();
        copy.clear();
        stream.offer(copy, width, height);
    }

    @Override public void close() {
        engine.close();
        preview.recycle();
    }
}
