using System.Diagnostics;
using System.IO;

namespace FrameBridge;

// Only the generated signal is exportable. The live desktop never reaches this path.
internal static class DemoExport
{
    internal static async Task Export(string path)
    {
        if (!Path.GetExtension(path).Equals(".mp4", StringComparison.OrdinalIgnoreCase))
            throw new ArgumentException("Choose a new MP4 path");
        string file = Path.GetFullPath(path);
        if (File.Exists(file)) throw new IOException("File exists");
        var options = new ProcessStartInfo("ffmpeg")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true
        };
        string[] parameters = ["-hide_banner","-loglevel","error","-n","-f","rawvideo",
            "-pixel_format","bgra","-video_size","768x432","-framerate","20","-i","pipe:0",
            "-f","lavfi","-i","anullsrc=channel_layout=stereo:sample_rate=48000",
            "-c:v","libx264","-pix_fmt","yuv420p","-preset","fast","-c:a","aac","-shortest",
            "-movflags","+faststart",file];
        foreach (var arg in parameters) options.ArgumentList.Add(arg);
        using var child = Process.Start(options) ?? throw new IOException("FFmpeg unavailable");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(45));
        using var encoder = new Encoder();
        var rx = new Receiver();
        var decoder = new FrameAssembler();
        var pixels = new byte[Frame.Bytes];
        try
        {
            for (int i = 1; i <= 120; i++)
            {
                using var frame = encoder.Encode(Scene.Generate(i), i, false);
                if (decoder.Decode(frame.Packet, rx.Sequence) is not { } decoded || !rx.Apply(decoded))
                    throw new InvalidDataException("Lost frame");
                frame.Commit();
                rx.Image.CopyPixels(pixels, Frame.Stride, 0);
                await child.StandardInput.BaseStream.WriteAsync(pixels, timeout.Token);
            }
            child.StandardInput.Close();
            await child.WaitForExitAsync(timeout.Token);
            if (child.ExitCode != 0) throw new IOException("FFmpeg export failed");
        }
        finally { if (!child.HasExited) child.Kill(); }
    }
}
