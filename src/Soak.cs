using System.Diagnostics;
using System.IO;

namespace FrameBridge;

// No enumeration or screen capture. Test the actual WPF dispatcher, native codec, TCP and TLS.
internal static class Soak
{
    public static async Task Run(int seconds)
    {
        if (seconds is < 10 or > 86400) throw new ArgumentOutOfRangeException(nameof(seconds));
        var pixels = Scene.Generate(1);
        var clock = Stopwatch.StartNew();
        long frames = 0, bytes = 0, peak = 0;
        int cycles = 0, nextReport = 5;
        using var self = Process.GetCurrentProcess();
        while (clock.Elapsed.TotalSeconds < seconds)
        {
            // Each cycle allocates a fresh sender, listener, decoder and WPF bitmap.
            await PeerChecks.Run().WaitAsync(TimeSpan.FromSeconds(25));
            using var wire = new Wire();
            using var encoder = new Encoder();
            var decoder = new FrameAssembler();
            var screen = new Receiver();
            using var pace = new PeriodicTimer(TimeSpan.FromMilliseconds(50));
            double until = Math.Min(seconds, clock.Elapsed.TotalSeconds + 60);
            int seq = 0;
            cycles++;
            do
            {
                await pace.WaitForNextTickAsync();
                int x = 32 * (int)(frames % (Frame.W / 32));
                for (int y=Frame.H/2; y<Frame.H/2+64; ++y)
                    Array.Fill(pixels, (byte)((frames / (Frame.W/32)) % 2 == 0 ? 235 : 30), y*Frame.Stride+4*x, 128);
                using var tx = encoder.Encode(pixels, ++seq, seq%100 == 0, false);
                var packet = await wire.Transfer(tx.Packet);
                var image = decoder.Decode(packet, screen.Sequence);
                if (image == null || !screen.Apply(image) || screen.Sequence != seq)
                    throw new InvalidDataException("Display diverged from source sequence");
                tx.Commit();
                frames++;
                bytes += packet.Length;
                if (clock.Elapsed.TotalSeconds >= nextReport)
                {
                    self.Refresh();
                    var rss = self.WorkingSet64;
                    peak = Math.Max(peak,rss);
                    Console.WriteLine(FormattableString.Invariant(
                        $"sample,{clock.Elapsed.TotalSeconds:F2},{frames},{bytes},{cycles},{self.TotalProcessorTime.TotalMilliseconds:F0},{rss},{self.PrivateMemorySize64},{self.HandleCount}"));
                    Console.Out.Flush();
                    if (self.PrivateMemorySize64 > 1536L*1024*1024) throw new InvalidOperationException("Process budget exceeded");
                    nextReport += 5;
                }
            } while (clock.Elapsed.TotalSeconds < until);
        }
        Check.That(frames > 0, $"synthetic soak · {seconds}s, {frames} frames, {cycles} cycles, peak RSS {peak} bytes");
    }
}
