using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace FrameBridge;

// For the opt-in duplex test only. Never write a screenshot or a complete captured frame.
internal sealed class ReportProof(bool saveCrop = true)
{
    private readonly byte[] buffer = new byte[Frame.Bytes];
    public bool Matched { get; private set; }
    public bool Portrait { get; private set; }
    public bool Restored { get; private set; }
    private bool Border(int x, int y)
    {
        int p = Frame.Stride * y + x * 4;
        return buffer[p] >= 218 && buffer[p+1] is >= 102 and <= 164 && buffer[p+2] is >= 165 and <= 230;
    }

    // Find the outer frame by a vote along each edge. A single JPEG seam or
    // navigation overlay near the centre cannot become the edge on its own.
    private int Edge(int length, int direction, bool horizontal, int from, int to)
    {
        for (int pos = direction == 1 ? 0 : length-1; pos>=0 && pos<length; pos+=direction)
        {
            int hits=0;
            for(int i=2; i<=14; i++)
            {
                int q = from + (to-from)*i/16;
                if (horizontal ? Border(q,pos) : Border(pos,q)) hits++;
            }
            if (hits >= 10) return pos;
        }
        return -1;
    }

    internal void Inspect(WriteableBitmap image)
    {
        if (Restored) return;
        image.CopyPixels(buffer, Frame.Stride, 0);
        int x = Edge(Frame.W,1,false,Frame.H*4/10, Frame.H*6/10);
        int right = Edge(Frame.W,-1,false,Frame.H*4/10, Frame.H*6/10);
        if (x < 0 || right-x < 169) return;
        int y = Edge(Frame.H,1,true,x,right);
        int bottom = Edge(Frame.H,-1,true,x,right);
        int w = right-x+1, h = bottom-y+1;
        if (y < 0 || h < 90 || Math.Abs(w*9-h*16) > w*.45) return;
        int red = (y+h*77/100)*Frame.Stride + (x+w/8)*4;
        int blue = (y+h*77/100)*Frame.Stride + (x+w*7/8)*4;
        int green = (y+h*77/100)*Frame.Stride + (x+w/2)*4;
        if (buffer[red+2] <= 200 || buffer[red] >= 150 || buffer[blue] <= 190 ||
            buffer[blue+2] >= 150 || buffer[green+1] <= 180 || buffer[green+2] >= 150) return;
        if (w < Frame.W * .46) { if (Matched) Portrait = true; return; }
        if (w < Frame.W * .66) return;
        if (Matched) { Restored = Portrait; return; }
        if (!saveCrop) { Matched = true; return; }
        int inset = Math.Max(2,w/160);
        for (int i=1; i<20; i++)
            if (!Border(x+w*i/20, y+inset) || !Border(x+w*i/20, bottom-inset) ||
                !Border(x+inset, y+h*i/20) || !Border(right-inset, y+h*i/20)) return;
        Directory.CreateDirectory("artifacts");
        using var file = File.Create("artifacts/mobile-proof.png");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(new CroppedBitmap(image, new Int32Rect(x, y, w, h))));
        encoder.Save(file);
        Matched = true;
    }
}
