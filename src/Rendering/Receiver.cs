using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FrameBridge;

internal sealed class Receiver
{
    private static readonly byte[] Blank = new byte[Frame.Bytes];
    public WriteableBitmap Image { get; } = new(Frame.W, Frame.H, 96, 96, PixelFormats.Bgr32, null);
    public int Sequence { get; private set; }

    public bool Apply(DecodedFrame frame)
    {
        Image.VerifyAccess();
        if (frame.Sequence <= Sequence || frame.Basis != 0 && frame.Basis != Sequence) return false;
        Image.Lock();
        try
        {
            foreach (var tile in frame.Regions)
            {
                var rect = new Int32Rect(tile.X, tile.Y, tile.W, tile.H);
                Image.WritePixels(rect, frame.Pixels, Frame.Stride, tile.X, tile.Y);
            }
            Sequence = frame.Sequence;
        }
        finally { Image.Unlock(); }
        return true;
    }

    public void Clear()
    {
        Image.VerifyAccess();
        Image.WritePixels(new Int32Rect(0, 0, Frame.W, Frame.H), Blank, Frame.Stride, 0);
        Sequence = 0;
    }
}
