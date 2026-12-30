package lab.frame;

import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.RectF;
import android.view.SurfaceHolder;

/** Software canvas only. Render and bitmap disposal are serialized on the same looper. */
final class PreviewRenderer {
    private final Paint image = new Paint(Paint.FILTER_BITMAP_FLAG);
    private final Paint stroke = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final RectF bounds = new RectF();

    PreviewRenderer() {
        stroke.setStyle(Paint.Style.STROKE);
        stroke.setStrokeWidth(3f);
        stroke.setColor(0xffffc663);
    }

    boolean draw(SurfaceHolder surface, RgbaFrame frame) {
        if (surface == null || !surface.getSurface().isValid()) return false;
        Canvas canvas = surface.lockCanvas();
        if (canvas == null) return false;
        try {
            canvas.drawColor(0xff0c131c);
            if (frame == null || frame.count == 0) return false;
            float scale = Math.min((float)canvas.getWidth() / frame.width,
                    (float)canvas.getHeight() / frame.height);
            float left = (canvas.getWidth() - frame.width * scale) / 2;
            float top = (canvas.getHeight() - frame.height * scale) / 2;
            bounds.set(left, top, left + frame.width * scale, top + frame.height * scale);
            canvas.drawBitmap(frame.preview, null, bounds, image);
            for (int i = 0; i < frame.regions * 4; i += 4) {
                float x = left + frame.boxes[i] * scale;
                float y = top + frame.boxes[i+1] * scale;
                canvas.drawRect(x, y, x + frame.boxes[i+2] * scale,
                        y + frame.boxes[i+3] * scale, stroke);
            }
            return true;
        } finally {
            surface.unlockCanvasAndPost(canvas);
        }
    }
}
