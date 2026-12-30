using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace FrameBridge;

internal static class Checks
{
    public static async Task Run()
    {
        await Loopback();
        Assembly();
        Compatibility();
        await QueueAndShutdown().WaitAsync(TimeSpan.FromSeconds(10));
        await CaptureFallback().WaitAsync(TimeSpan.FromSeconds(10));
        await UiCommands().WaitAsync(TimeSpan.FromSeconds(10));
    }

    private static void Reject<T>(Action operation) where T : Exception
    {
        try { operation(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }

    private static async Task Loopback()
    {
        using var encoder = new Encoder();
        using var wire = new Wire();
        var decoder = new FrameAssembler();
        var rx = new Receiver();
        long raw = 0, sent = 0;
        for (var i = 1; i <= 60; ++i)
        {
            using var frame = encoder.Encode(Scene.Generate(i), i, false);
            raw += frame.Baseline!.Value;
            sent += frame.Packet.Length;
            var packet = await wire.Transfer(frame.Packet);
            var result = decoder.Decode(packet, rx.Sequence);
            if (result is null || !rx.Apply(result) || rx.Apply(result) || decoder.Decode(packet, rx.Sequence) != null)
                throw new InvalidDataException("Sequence");
            frame.Commit();
        }
        Check.That(rx.Sequence == 60 && sent < raw, $"60 frames over TCP: full={raw} sent={sent} bytes");
        using (var empty = encoder.Encode(Scene.Generate(60), 61, false))
        {
            Check.That(empty.Regions.Length == 0 && empty.Packet.Length == 16, "unchanged frame");
            empty.Commit(); // Deliberately advance the sender alone to simulate a lost base.
        }
        using (var gap = encoder.Encode(Scene.Generate(62), 62, false))
        {
            var packet = await wire.Transfer(gap.Packet);
            Check.That(packet.Basis == 61 && decoder.Decode(packet, rx.Sequence) is null && rx.Sequence == 60,
                "missing base frame rejected");
        }
        using (var key = encoder.Encode(Scene.Generate(63), 63, false))
        {
            var decoded = decoder.Decode(await wire.Transfer(key.Packet), rx.Sequence);
            Check.That(decoded is { Basis: 0 } && rx.Apply(decoded), "next frame automatically restores image");
            key.Commit();
        }
        var restored = new byte[Frame.Bytes];
        rx.Image.CopyPixels(restored, Frame.Stride, 0);
        Check.That(restored.Where((b, i) => i % 4 == 1).Any(b => b > 150), "decoded waveform");
        await ReadFailure<EndOfStreamException>([16, 0, 0, 0, 42]);
        await ReadFailure<EndOfStreamException>([1, 0, 0]);
        await ReadFailure<InvalidDataException>([0, 0, 0, 0]);
        await ReadFailure<InvalidDataException>([1, 0, 64, 0]);
        await ReadFailure<OperationCanceledException>([16, 0, 0, 0], new CancellationToken(true));
        Check.That(true, "short header, truncated body, invalid length and read cancellation");
    }

    private static async Task ReadFailure<T>(byte[] bytes, CancellationToken ct = default) where T : Exception
    {
        using var stream = new MemoryStream(bytes);
        try { await Wire.Read(stream, new byte[64], ct); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }

    private static void Assembly()
    {
        using var encoder = new Encoder();
        var decoder = new FrameAssembler();
        var receiver = new Receiver();
        byte[] pixels = new byte[Frame.Bytes];
        using (var first = encoder.Encode(pixels, 1, false))
        {
            if (!receiver.Apply(decoder.Decode(first.Packet, 0)!)) throw new Exception("First frame");
            first.Commit();
        }
        Reject<InvalidDataException>(() => encoder.Encode([1], 2, false));
        // Two distant rectangles. Corrupting the second must not display the first.
        for (int y = 0; y < 32; y++)
        {
            Array.Fill(pixels, (byte)255, y * Frame.Stride, 32 * 4);
            Array.Fill(pixels, (byte)255, (y + 64) * Frame.Stride + 128 * 4, 32 * 4);
        }
        using (var second = encoder.Encode(pixels, 2, false, false))
        {
            Check.That(second.Baseline is null && second.Regions.Length == 2, "two patches without a baseline JPEG");
            Reject<InvalidDataException>(() => encoder.Encode(pixels, 3, false));
            var packet = second.Packet;
            int last = 36 + packet.Read(32);
            void Bad(int offset, int value)
            {
                var copy = new Packet(packet.Content.ToArray(), packet.Length);
                Packet.Write(copy.Bytes, offset, value);
                Reject<InvalidDataException>(() => decoder.Decode(copy, 1));
            }
            Bad(0, packet.Length);
            Bad(12, -1);
            Bad(12, 65);
            Bad(12, 1);
            Bad(16, int.MaxValue);
            Bad(24, 30);
            Bad(32, int.MaxValue);
            Bad(last + 20, 0);
            var overlap = new Packet(packet.Content.ToArray(), packet.Length);
            Packet.Write(overlap.Bytes, last, 0);
            Packet.Write(overlap.Bytes, last + 4, 0);
            Reject<InvalidDataException>(() => decoder.Decode(overlap, 1));
            var restored = new byte[Frame.Bytes];
            receiver.Image.CopyPixels(restored, Frame.Stride, 0);
            Check.That(receiver.Sequence == 1 && restored[0] == 0, "malformed second patch leaves display unchanged");
            if (!receiver.Apply(decoder.Decode(packet, 1)!)) throw new Exception("Delta was not applied");
            receiver.Image.CopyPixels(restored, Frame.Stride, 0);
            Check.That(restored[0] == 255 && restored[64 * Frame.Stride + 128 * 4] == 255 &&
                restored[64 * Frame.Stride] == 0, "nonzero patch coordinates and stride");
            second.Commit();
        }
        pixels[0] = 0;
        using (var discarded = encoder.Encode(pixels, 3, false)) { }
        using var recovery = encoder.Encode(pixels, 4, false);
        Check.That(recovery.Packet.Basis == 0 && recovery.Regions.Single() == Frame.Whole,
            "discarded candidate forces a fresh base");
        recovery.Commit();
        Reject<InvalidOperationException>(recovery.Commit);
    }

    private static void Compatibility()
    {
        byte[] pixels = Scene.Generate(4);
        using var engine = new Encoder();
        using var first = engine.Encode(pixels, 1, false);
        using var stream = new MemoryStream(first.Packet.Bytes, 36, first.Packet.Length - 36, false);
        var bitmap = BitmapFrame.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
        Check.That(bitmap.PixelWidth == Frame.W && bitmap.PixelHeight == Frame.H, "native JPEG read by WPF");

        var legacy = new JpegBitmapEncoder { QualityLevel = 82 };
        legacy.Frames.Add(BitmapFrame.Create(BitmapSource.Create(Frame.W, Frame.H, 96, 96,
            PixelFormats.Bgr32, null, pixels, Frame.Stride)));
        using var output = new MemoryStream();
        legacy.Save(output);
        byte[] previous = new byte[36 + output.Length];
        first.Packet.Content.Span[..36].CopyTo(previous);
        output.ToArray().CopyTo(previous, 36);
        Packet.Write(previous, 0, previous.Length - 4);
        Packet.Write(previous, 32, previous.Length - 36);
        Check.That(new FrameAssembler().Decode(new Packet(previous, previous.Length), 0)?.Regions.Single()
            == Frame.Whole, "v0.1 WPF JPEG read by native decoder");
    }

    private static async Task QueueAndShutdown()
    {
        var pool = new FrameBufferPool();
        var a = pool.Rent();
        var b = pool.Rent();
        var c = pool.Rent();
        Reject<InvalidOperationException>(() => pool.Rent());
        a.Dispose(); a.Dispose(); b.Dispose(); c.Dispose();
        Reject<ObjectDisposedException>(() => _ = a.Pixels);
        Check.That(pool.Available == 3, "bounded pool and duplicate return");

        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var resume = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var processing = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var seen = new List<(int Pixel, int Seq, int Basis)>();
        var pipe = new FramePipeline(async (d, ct) =>
        {
            int value = d.Input.Lease.Pixels[0];
            seen.Add((value, d.Frame.Sequence, d.Frame.Basis));
            if (value == 1) { started.SetResult(); await resume.Task.WaitAsync(ct); }
            if (value == 4) { processing.SetResult(); await Task.Delay(Timeout.Infinite, ct); }
            return true;
        }, (_, e) => Task.FromException(e));
        Task<bool> Submit(byte value)
        {
            var lease = pool.Rent();
            Array.Clear(lease.Pixels);
            lease.Pixels[0] = value;
            var done = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            pipe.Submit(new Capture(lease, 0, false, false, "test", done));
            return done.Task;
        }
        try
        {
            var first = Submit(1);
            await started.Task;
            var dropped = Submit(2);
            var latest = Submit(3);
            Check.That(!await dropped, "old pending input dropped");
            resume.SetResult();
            Check.That(await first && await latest && seen.SequenceEqual([(1, 1, 0), (3, 2, 1)]),
                "no wire sequence gap after queue replacement");
            var active = Submit(4);
            await processing.Task;
            var waiting = Submit(5);
            await Task.WhenAll(pipe.DisposeAsync().AsTask(), pipe.DisposeAsync().AsTask());
            Check.That(!await active && !await waiting && !await Submit(6) && pool.Available == 3,
                "stop while presenting, queue drain, repeated stop and post-stop input");
        }
        finally { await pipe.DisposeAsync(); }
    }

    private static async Task CaptureFallback()
    {
        int reads = 0;
        using var source = new DesktopCapture(pixels =>
        {
            if (++reads == 1) { Array.Clear(pixels); return 1; }
            return reads == 2 ? 0 : -1;
        }, pixels => { Array.Clear(pixels); return 1; });
        await using var model = new Workspace(() => source);
        model.Screen.Execute(null);
        Check.That(await model.StepAsync(true) && model.SourceName.EndsWith("DXGI"), "simulated DXGI capture");
        Check.That(!await model.StepAsync(true) && reads == 2, "capture timeout skips input");
        Check.That(await model.StepAsync(true) && model.SourceName.EndsWith("GDI") &&
            model.Received.Contains("전체 복원"), "simulated device loss selects GDI with a new base");
        Check.That(await model.StepAsync(true) && reads == 3 && model.Received.Contains("변경 없음"),
            "unchanged frame after fallback");
        model.Screen.Execute(null);
        Reject<ObjectDisposedException>(() => source.Read(new byte[Frame.Bytes]));
    }

    private static async Task UiCommands()
    {
        await using var model = new Workspace();
        await model.OpenAsync(true);
        Check.That(model.Left != null && model.Received.Contains("변경 영역"), "synthetic startup and delta");
        var stale = model.StepAsync(true);
        model.Pause.Execute(null);
        Check.That(!await stale && !await model.StepAsync(true), "stale presentation rejected on pause");
        model.Pause.Execute(null);
        await model.StepAsync(true);
        Check.That(model.Full == model.Sent && model.Received.Contains("전체 복원"), "resume with key frame");
        model.Mode.Execute(null);
        await model.StepAsync(true);
        await model.StepAsync(true);
        Check.That(model.Full == model.Sent, "full mode");
        model.Mode.Execute(null);
        model.Measure.Execute(null);
        await model.StepAsync(true);
        await model.StepAsync(true);
        Check.That(model.Full == "—" && model.Savings == "—" && model.Received.Contains("변경 영역"),
            "delta without reference measurement");
        model.Measure.Execute(null);
        model.Reset.Execute(null);
        await model.StepAsync(true);
        Check.That(model.Received.Contains("전체 복원") && model.Full != "—", "manual recovery");
        // Toggle intent only. Never read a screen in automated tests.
        model.Screen.Execute(null);
        model.Screen.Execute(null);
        Check.That(model.Left is null && await model.StepAsync(true) && model.Received.Contains("전체 복원"),
            "source reset without capturing desktop");
        await model.DisposeAsync();
    }
}
