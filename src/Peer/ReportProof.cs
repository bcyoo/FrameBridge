using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;

namespace FrameBridge;

// For the opt-in duplex test only. Never write a screenshot or a complete captured frame.
internal sealed class ReportProof
{
    private readonly byte[] buffer = new byte[Frame.Bytes];
    public bool Saved { get; private set; }
    public bool Portrait { get; private set; }
    public bool Restored { get; private set; }
    private bool Border(int x, int y)
    {
        int p = Frame.Stride * y + x * 4;
        return buffer[p] >= 218 && buffer[p+1] is >= 102 and <= 164 && buffer[p+2] is >= 165 and <= 230;
    }

    internal void Inspect(WriteableBitmap image)
    {
        if (Restored) return;
        image.CopyPixels(buffer, Frame.Stride, 0);
        int cx = Frame.W/2, cy = Frame.H/2;
        int x = 0, y = 0, right = Frame.W-1, bottom = Frame.H-1;
        while (x < cx && !Border(x, cy)) ++x;
        while (right > cx && !Border(right, cy)) --right;
        while (y < cy && !Border(cx, y)) ++y;
        while (bottom > cy && !Border(cx, bottom)) --bottom;
        int w = right-x+1, h = bottom-y+1;
        if (w < 170 || h < 90 || Math.Abs(w*9-h*16) > 110) return;
        int red = (y+h*77/100)*Frame.Stride + (x+w/8)*4;
        int blue = (y+h*77/100)*Frame.Stride + (x+w*7/8)*4;
        if (buffer[red+2] <= 200 || buffer[red] >= 150 || buffer[blue] <= 190 || buffer[blue+2] >= 150)
            return;
        if (w < 350) { if (Saved) Portrait = true; return; }
        if (w < 510) return;
        if (Saved) { Restored = Portrait; return; }
        for (int i=1; i<20; i++)
            if (!Border(x+w*i/20, y+5) || !Border(x+w*i/20, bottom-5) ||
                !Border(x+5, y+h*i/20) || !Border(right-5, y+h*i/20)) return;
        Directory.CreateDirectory("artifacts");
        using var file = File.Create("artifacts/mobile-proof.png");
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(new CroppedBitmap(image, new Int32Rect(x, y, w, h))));
        encoder.Save(file);
        Saved = true;
    }
}
