package lab.frame;

import android.content.Context;
import android.graphics.Canvas;
import android.graphics.Paint;
import android.util.AttributeSet;
import android.view.View;
import java.nio.ByteBuffer;
import java.util.Locale;

// The UI thread owns both the direct buffer and the native handle.
public final class TileSurface extends View {
    private static final int WIDTH=512, HEIGHT=288, STRIDE=WIDTH*4+28;
    private final ByteBuffer plane=ByteBuffer.allocateDirect(STRIDE*HEIGHT);
    private final int[] boxes=new int[64*4];
    private final Paint ink=new Paint(Paint.ANTI_ALIAS_FLAG);
    private int cursor=140;
    private NativeFrameBridge bridge;
    private boolean running=true;

    public TileSurface(Context context) { this(context, null); }
    public TileSurface(Context context, AttributeSet attrs) {
        super(context, attrs);
        setContentDescription(context.getString(R.string.demo_play));
        setOnClickListener(v -> {
            running = !running;
            setContentDescription(context.getString(running ? R.string.demo_play : R.string.demo_pause));
            invalidate();
        });
    }
    @Override protected void onAttachedToWindow() {
        super.onAttachedToWindow();
        bridge = new NativeFrameBridge(WIDTH, HEIGHT);
        invalidate();
    }
    @Override protected void onDetachedFromWindow() {
        if (bridge != null) bridge.close();
        bridge = null;
        super.onDetachedFromWindow();
    }
    @Override protected void onDraw(Canvas canvas) {
        canvas.drawColor(0xff0c131c);
        if(bridge==null || !isShown()) return;
        int before=cursor;
        if(running) cursor=(cursor+5)%WIDTH;
        for(int row=48;row<240;++row) {
            plane.putInt(row*STRIDE+before*4,0);
            plane.putInt(row*STRIDE+cursor*4,0xffffffff);
            // The entire right edge would light up if padding were compared.
            plane.putInt(row*STRIDE+WIDTH*4,cursor);
        }
        int n=bridge.scan(plane, STRIDE, boxes);
        float scale=Math.min(getWidth()/560f,getHeight()/500f);
        canvas.save();
        canvas.translate((getWidth()-WIDTH*scale)/2,(getHeight()-HEIGHT*scale)/2);
        canvas.scale(scale,scale);
        ink.setTextSize(26);
        ink.setColor(0xfff2fcff);
        canvas.drawText("JNI    /    Tile comparison",0,-46,ink);
        ink.setTextSize(16);
        ink.setColor(0xffa8bed2);
        canvas.drawText("Row stride 2076 B    ·    Pixel data 2048 B",0,-16,ink);
        ink.setColor(0xff213447);
        for(int x=0;x<=WIDTH;x+=32) canvas.drawLine(x,0,x,HEIGHT,ink);
        for(int y=0;y<=HEIGHT;y+=32) canvas.drawLine(0,y,WIDTH,y,ink);
        ink.setColor(0x88fcb957);
        for(int i=0;i<n*4;i+=4) canvas.drawRect(boxes[i],boxes[i+1],
            boxes[i]+boxes[i+2],boxes[i+1]+boxes[i+3],ink);
        ink.setColor(0xff59e4bf);
        ink.setStrokeWidth(2);
        canvas.drawLine(cursor,48,cursor,240,ink);
        canvas.drawText(String.format(Locale.ROOT,"%d runs    ·    28 bytes of padding    ·    Tap to %s",
            n,running?"pause":"resume"),0,HEIGHT+35,ink);
        canvas.restore();
        if(running) postInvalidateDelayed(75);
    }
}
