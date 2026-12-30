using System.IO;
namespace FrameBridge;

internal static class Checks
{
    public static async Task Run()
    {
        using var encoder = new Encoder();
        using var wire = new Wire();
        var rx = new Receiver();
        long raw = 0, sent = 0;
        for (var i = 1; i <= 60; ++i)
        {
            var frame = encoder.Encode(Scene.Generate(i), i, false);
            raw += frame.Baseline;
            sent += frame.Packet.Length;
            var payload = await wire.Transfer(frame.Packet);
            if (!rx.Apply(payload) || rx.Apply(payload)) throw new InvalidDataException("sequence");
        }
        Check.That(rx.Sequence == 60 && sent < raw, $"60 frames over TCP: full={raw} sent={sent} bytes");
        var frozen = Scene.Generate(60);
        var empty = encoder.Encode(frozen, 61, false);
        Check.That(empty.Regions.Length == 0 && empty.Packet.Length == 16, "unchanged frame");
        var gap = encoder.Encode(Scene.Generate(62), 62, false);
        Check.That(!rx.Apply(await wire.Transfer(gap.Packet)), "missing base frame rejected");
        var key = encoder.Encode(Scene.Generate(63), 63, true);
        Check.That(rx.Apply(await wire.Transfer(key.Packet)), "key frame restores image");
        var restored = new byte[Encoder.W * Encoder.H * 4];
        rx.Image.CopyPixels(restored, Encoder.W * 4, 0);
        Check.That(restored.Where((b, i) => i % 4 == 1).Any(b => b > 150), "decoded waveform");
        try { await Wire.Read(new MemoryStream([16, 0, 0, 0, 42]), default); throw new Exception(); }
        catch (EndOfStreamException) { Check.That(true, "short read"); }
    }
}
