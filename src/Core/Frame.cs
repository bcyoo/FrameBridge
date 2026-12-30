using System.Runtime.InteropServices;

namespace FrameBridge;

internal static class Frame
{
    internal const int W = 768, H = 432, Stride = W * 4, Bytes = Stride * H;
    internal const int TileSize = 32, MaxRegions = 64;
    internal static readonly Tile Whole = new(0, 0, W, H);
}

[StructLayout(LayoutKind.Sequential)]
internal readonly record struct Tile(int X, int Y, int W, int H)
{
    internal int Offset => Y * Frame.Stride + X * 4;
    internal bool Valid => W > 0 && W <= Frame.W && H > 0 && H <= Frame.H &&
        X >= 0 && X <= Frame.W - W && Y >= 0 && Y <= Frame.H - H;
    internal bool Intersects(Tile t) => X < t.X + t.W && t.X < X + W && Y < t.Y + t.H && t.Y < Y + H;
}
