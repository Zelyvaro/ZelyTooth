package com.primesyntax.zelytooth.server;

import android.media.AudioAttributes;
import android.media.AudioFormat;
import android.media.AudioTrack;

import java.util.ArrayDeque;
import java.util.List;

/**
 * Son du PC joué sur la sortie musique du téléphone, donc sur l'enceinte Bluetooth connectée.
 * Le PC envoie du PCM 16 bits stéréo par paquets de 10 ms. Une file courte absorbe les à-coups du réseau :
 * au-delà de {@code maxMs} en attente, les plus anciens paquets sont jetés pour que le retard ne s'accumule pas.
 */
final class AudioOut {
    /** Types AudioDeviceInfo : A2DP, appareil auditif, casque / enceinte / diffusion Bluetooth basse consommation. */
    private static final int[] BLUETOOTH = { 8, 23, 26, 27, 30 };
    private static final AudioAttributes MEDIA = new AudioAttributes.Builder()
            .setUsage(AudioAttributes.USAGE_MEDIA).setContentType(AudioAttributes.CONTENT_TYPE_MUSIC).build();

    private final ArrayDeque<byte[]> queue = new ArrayDeque<>();
    private final int rate, bytesPerMs, maxMs;
    private final AudioTrack track;
    private final Thread thread;
    private volatile boolean running = true;
    private int queued;

    AudioOut(int rate, boolean wifi) {
        this.rate = rate;
        this.bytesPerMs = rate * 4 / 1000;
        // Le Wi-Fi a des à-coups de plusieurs dizaines de ms : on garde plus de marge.
        this.maxMs = wifi ? 160 : 80;
        AudioFormat f = new AudioFormat.Builder().setSampleRate(rate).setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO).build();
        int min = AudioTrack.getMinBufferSize(rate, AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_16BIT);
        track = new AudioTrack.Builder().setAudioAttributes(MEDIA).setAudioFormat(f).setBufferSizeInBytes(Math.max(min * 2, bytesPerMs * 40))
                .setTransferMode(AudioTrack.MODE_STREAM).setPerformanceMode(AudioTrack.PERFORMANCE_MODE_LOW_LATENCY).build();
        track.play();
        thread = new Thread(this::loop, "zelytooth-audio");
        thread.setPriority(Thread.MAX_PRIORITY);
        thread.setDaemon(true);
        thread.start();
    }

    int rate() { return rate; }

    void push(byte[] pcm, int off, int len) {
        byte[] b = new byte[len & ~3];
        System.arraycopy(pcm, off, b, 0, b.length);
        synchronized (queue) {
            queue.addLast(b);
            queued += b.length;
            while (queued > maxMs * bytesPerMs && queue.size() > 1) queued -= queue.removeFirst().length;
            queue.notify();
        }
    }

    private void loop() {
        while (running) {
            byte[] b;
            synchronized (queue) {
                while (running && queue.isEmpty()) {
                    try { queue.wait(); } catch (InterruptedException e) { return; }
                }
                if (!running) return;
                b = queue.removeFirst();
                queued -= b.length;
            }
            track.write(b, 0, b.length);
        }
    }

    void close() {
        running = false;
        synchronized (queue) { queue.clear(); queue.notify(); }
        try { thread.join(500); } catch (InterruptedException ignored) { }
        try { track.pause(); track.flush(); track.release(); } catch (Throwable ignored) { }
    }

    /** Enceinte ou casque Bluetooth vers lequel part la musique du téléphone, ou "" (haut-parleur, filaire…). */
    static String bluetoothOutput() {
        try {
            Class<?> as = Class.forName("android.media.AudioSystem");
            List<?> list;
            try {
                list = (List<?>) as.getMethod("getDevicesForAttributes", AudioAttributes.class, boolean.class).invoke(null, MEDIA, false);
            } catch (NoSuchMethodException e) { // Android 12
                list = (List<?>) as.getMethod("getDevicesForAttributes", AudioAttributes.class).invoke(null, MEDIA);
            }
            if (list == null) return "";
            for (Object d : list) {
                Class<?> c = d.getClass();
                int type = (int) c.getMethod("getType").invoke(d);
                boolean bt = false;
                for (int t : BLUETOOTH) bt |= t == type;
                if (!bt) continue;
                String name = BtBattery.name((String) c.getMethod("getAddress").invoke(d));
                if (name.isEmpty()) name = (String) c.getMethod("getName").invoke(d);
                return name == null || name.isEmpty() ? "Enceinte Bluetooth" : name;
            }
        } catch (Throwable ignored) { }
        return "";
    }
}
