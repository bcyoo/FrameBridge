package lab.frame;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.graphics.Typeface;
import android.view.View;
import java.util.Locale;

/** Only the instrumentation APK contains this moving source. */
final class TestCard extends View {
    private final Paint ink = new Paint(Paint.ANTI_ALIAS_FLAG);
    int tick;

    TestCard(Context context) {
        super(context);
        ink.setTypeface(Typeface.create(Typeface.MONOSPACE, Typeface.BOLD));
    }

    @Override protected void onDraw(Canvas canvas) {
        canvas.drawColor(0xff08111d);
        float scale = Math.min(getWidth() / 768f, getHeight() / 432f) * .94f;
        canvas.save();
        canvas.translate((getWidth()-scale*768)/2f, (getHeight()-scale*432)/2f);
        canvas.scale(scale, scale);
        paint(canvas, ++tick);
        canvas.restore();
        postInvalidateDelayed(120);
    }

    void paint(Canvas c, int index) {
        ink.setColor(0xffc683ff);
        c.drawRect(0, 0, 768, 432, ink);
        ink.setColor(0xff10172b);
        c.drawRect(11, 11, 757, 421, ink);
        text(c, "FRAMEBRIDGE   /   ANDROID", 38, 52, 18, 0xffcfadff);
        text(c, "RGBA   >   JNI   >   WPF", 496, 52, 16, 0xffb9c4db);
        text(c, "Screen capture", 36, 110, 38, 0xfff5f7ff);
        text(c, String.format(Locale.ROOT, "FRAME  %05d", index), 540, 106, 25, 0xffffd274);
        for (int i=0; i<24; i++) {
            float x = 40+i*29;
            ink.setColor(0xff26344c);
            c.drawRoundRect(x, 142, x+20, 276, 5, 5, ink);
            ink.setColor(i == index%24 ? 0xffffd274 : 0xffa38aff);
            float height = (float)(65+48*Math.sin(i*.64));
            c.drawRoundRect(x, 276-height, x+20, 276, 5, 5, ink);
        }
        int[] colors = {0xfff8735c, 0xffffc761, 0xff5fdfae, 0xff42c9f2, 0xff668cf5};
        for (int i=0; i<5; ++i) {
            ink.setColor(colors[i]);
            c.drawRoundRect(40+i*140, 304, 172+i*140, 356, 6, 6, ink);
        }
        text(c, "02   /   MOBILE", 40, 395, 16, 0xffb9c4db);
        text(c, "32 PX TILES   /   JPEG 82", 483, 395, 16, 0xffb9c4db);
    }

    private void text(Canvas c, String s, int x, int y, float size, int color) {
        ink.setTextSize(size);
        ink.setColor(color);
        c.drawText(s, x, y, ink);
    }
}
