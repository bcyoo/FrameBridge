package lab.frame;

import android.os.Process;
import java.util.ArrayList;
import java.util.Collections;
import java.util.Locale;
import java.io.BufferedReader;
import java.io.FileReader;

final class MetricWindow implements MobileStream.Sample {
    private final ArrayList<Double> wait = new ArrayList<>(), encode = new ArrayList<>(),
            feedback = new ArrayList<>(), total = new ArrayList<>(), rx = new ArrayList<>(),
            memory = new ArrayList<>();
    private long bytes;
    private int offered, replaced, empty;
    private final long start = System.nanoTime(), cpu = Process.getElapsedCpuTime();

    public synchronized void offer(boolean pending) {
        offered++;
        if (pending) replaced++;
    }

    public synchronized void applied(long input, long work, long packed, int length, boolean changed) {
        long now = System.nanoTime();
        bytes += length + 28;
        if (!changed) { empty++; return; }
        wait.add((work-input)/1e6);
        encode.add((packed-work)/1e6);
        feedback.add((now-packed)/1e6);
        total.add((now-input)/1e6);
    }

    public synchronized void display(long begin) { rx.add((System.nanoTime()-begin)/1e6); }

    void sample() throws java.io.IOException {
        try (BufferedReader reader = new BufferedReader(new FileReader("/proc/self/status"))) {
            String line;
            while ((line = reader.readLine()) != null) {
                if (!line.startsWith("VmRSS:")) continue;
                memory.add(Double.parseDouble(line.trim().split("\\s+")[1])/1024.0);
                return;
            }
            throw new java.io.IOException("Process RSS unavailable");
        }
    }

    private static double p(ArrayList<Double> samples, int percentile) {
        if (samples.isEmpty()) return 0;
        Collections.sort(samples);
        return samples.get((samples.size()*percentile+99)/100-1);
    }

    synchronized String result(String phase) {
        double seconds = (System.nanoTime()-start)/1e9;
        double core = (Process.getElapsedCpuTime()-cpu)/(seconds*10.0);
        double[] values = {seconds, offered, replaced, total.size(), empty, total.size()/seconds, bytes,
            p(wait,50),p(wait,95),p(encode,50),p(encode,95),p(feedback,50),p(feedback,95),
            p(total,50),p(total,95),rx.size(),p(rx,50),p(rx,95),core,p(memory,50),p(memory,100)};
        StringBuilder result = new StringBuilder("android,").append(phase);
        for (double value : values) result.append(String.format(Locale.US,",%.3f",value));
        return result.toString();
    }
}
