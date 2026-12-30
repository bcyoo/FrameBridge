using System.Diagnostics;
using System.Globalization;

namespace FrameBridge;

// An opt-in window on the sender clock. No frame data or device identities go in the report.
internal sealed class Bench(string name)
{
    private readonly List<double> queue = [], encode = [], feedback = [], total = [], receive = [];
    private int offered, replaced, empty;
    private long bytes;
    private readonly long start = Stopwatch.GetTimestamp();
    private readonly TimeSpan cpu = CpuTime();
    private readonly List<double> memory = [];
    internal static TimeSpan CpuTime()
    {
        using var self = Process.GetCurrentProcess();
        return self.TotalProcessorTime;
    }
    internal void Sample()
    {
        using var self = Process.GetCurrentProcess();
        lock (memory) memory.Add(self.WorkingSet64 / 1048576d);
    }
    internal void Offer() => Interlocked.Increment(ref offered);
    internal void Discard() => Interlocked.Increment(ref replaced);
    internal void Applied(long input, long work, long packed, int size, bool changed)
    {
        var now = Stopwatch.GetTimestamp();
        lock (total)
        {
            bytes += size + 28;
            if (!changed) { empty++; return; }
            queue.Add(Stopwatch.GetElapsedTime(input,work).TotalMilliseconds);
            encode.Add(Stopwatch.GetElapsedTime(work,packed).TotalMilliseconds);
            feedback.Add(Stopwatch.GetElapsedTime(packed,now).TotalMilliseconds);
            total.Add(Stopwatch.GetElapsedTime(input,now).TotalMilliseconds);
        }
    }
    internal void Display(long begin)
    {
        double ms = Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
        lock (total) receive.Add(ms);
    }
    internal string Summary()
    {
        double seconds = Stopwatch.GetElapsedTime(start).TotalSeconds;
        double core = (CpuTime()-cpu).TotalSeconds / seconds * 100;
        Sample();
        static double P(List<double> values, int p)
        {
            if (values.Count == 0) return 0;
            values.Sort();
            return values[(values.Count*p+99)/100 - 1];
        }
        lock (total)
        lock (memory)
        {
            double[] stats = [seconds, offered, replaced, total.Count, empty, total.Count/seconds, bytes,
                P(queue,50),P(queue,95),P(encode,50),P(encode,95),P(feedback,50),P(feedback,95),
                P(total,50),P(total,95),receive.Count,P(receive,50),P(receive,95),
                core,P(memory,50),P(memory,100)];
            return "RESULT windows," + name + "," + string.Join(",", stats.Select(
                x => x.ToString("0.000", CultureInfo.InvariantCulture)));
        }
    }
}
