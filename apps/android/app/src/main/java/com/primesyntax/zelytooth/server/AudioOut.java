package com.primesyntax.zelytooth.server;

import android.media.AudioAttributes;
import android.media.AudioFormat;
import android.media.AudioTimestamp;
import android.media.AudioTrack;
import android.os.Build;
import android.os.SystemClock;

import java.io.File;
import java.io.FileWriter;
import java.io.IOException;
import java.util.ArrayList;
import java.util.Collections;
import java.util.List;
import java.util.Locale;

/**
 * Son du PC joué sur la sortie musique du téléphone, donc sur l'enceinte Bluetooth connectée.
 * Chaque paquet reçu est écrit tout de suite dans l'AudioTrack, sans file intermédiaire. Le retard ajouté par
 * ZelyTooth est la réserve gardée dans l'AudioTrack, réglée en continu : la plus petite possible
 * (15 ms en USB, 20 ms en Wi-Fi), agrandie seulement si le son manque (à-coup du réseau), réduite de nouveau
 * après une minute sans manque. Une réserve restée au-dessus de la cible est résorbée en jouant 0,5 % plus vite
 * (inaudible) : le retard ne s'accumule jamais et rien n'est coupé.
 */
final class AudioOut {
    /** Types AudioDeviceInfo : A2DP, appareil auditif, casque / enceinte / diffusion Bluetooth basse consommation. */
    private static final int[] BLUETOOTH = { 8, 23, 26, 27, 30 };
    private static final AudioAttributes MEDIA = new AudioAttributes.Builder()
            .setUsage(AudioAttributes.USAGE_MEDIA).setContentType(AudioAttributes.CONTENT_TYPE_MUSIC).build();
    /** Fichier témoin : s'il existe, mesures écrites dans /data/local/tmp/zelytooth-son.txt. */
    private static final File STATS_FLAG = new File("/data/local/tmp/zelytooth-son");

    private final int rate;
    private final boolean wifi;
    private final AudioTrack track;
    private final int minMs, maxMs, stepMs;
    private int targetMs;
    private long written; // trames écrites
    private boolean playing;
    private long lastPush, lastChange, lastStats, lastUnderrun, winStart, winMin = Long.MAX_VALUE;
    private int underruns, drops, raises, speedups;
    private boolean fast;
    private byte[] tmp = new byte[4096];
    private final AudioTimestamp ts = new AudioTimestamp();
    private final boolean stats = STATS_FLAG.exists();
    private final ArrayList<Integer> backlogs = new ArrayList<>();

    AudioOut(int rate, boolean wifi) {
        this.rate = rate;
        this.wifi = wifi;
        minMs = wifi ? 20 : 15;
        maxMs = wifi ? 200 : 80;
        stepMs = wifi ? 10 : 5;
        targetMs = minMs;
        AudioFormat f = new AudioFormat.Builder().setSampleRate(rate).setEncoding(AudioFormat.ENCODING_PCM_16BIT)
                .setChannelMask(AudioFormat.CHANNEL_OUT_STEREO).build();
        int min = AudioTrack.getMinBufferSize(rate, AudioFormat.CHANNEL_OUT_STEREO, AudioFormat.ENCODING_PCM_16BIT);
        track = new AudioTrack.Builder().setAudioAttributes(MEDIA).setAudioFormat(f)
                .setBufferSizeInBytes(Math.max(min, rate * 4 * 300 / 1000))
                .setTransferMode(AudioTrack.MODE_STREAM).build();
        // Pas de mode « faible latence » : Android y impose une piste rapide de ~20 ms, trop courte pour le réseau.
        applyTarget();
        lastChange = SystemClock.uptimeMillis();
    }

    int rate() { return rate; }

    private int frames(int ms) { return (int) ((long) rate * ms / 1000); }

    /** Réserve = cible + marge pour les paquets de 10 ms ; au-delà, l'écriture ne passe plus (paquet jeté). */
    /**
     * Seuil de départ = cible. Capacité utilisable = cible + marge (60 ms, et en Wi-Fi au moins la cible) :
     * les à-coups (paquets groupés après un trou du Wi-Fi, écritures Bluetooth par rafales) passent sans rien
     * jeter ; l'excédent est résorbé en douceur (voir {@link #shrink}).
     */
    private void applyTarget() {
        int room = wifi ? Math.max(60, targetMs) : 60;
        try { track.setBufferSizeInFrames(frames(targetMs + room)); } catch (Throwable ignored) { }
        if (Build.VERSION.SDK_INT >= 31) {
            try { track.setStartThresholdInFrames(frames(targetMs)); } catch (Throwable ignored) { }
        }
    }

    private long backlog() {
        if (!playing) return written;
        long head = track.getPlaybackHeadPosition() & 0xffffffffL;
        return Math.max(0, written - head);
    }

    /** Appelé par le fil de lecture du réseau : n'attend jamais. */
    void push(byte[] pcm, int off, int len) {
        len &= ~3;
        long now = SystemClock.uptimeMillis();
        long gap = lastPush == 0 ? 0 : now - lastPush;
        boolean pause = gap > 500; // le PC n'envoyait plus rien (aucun son)

        // Son manqué alors que les paquets arrivaient : à-coup du réseau, la réserve grandit.
        // Elle ne redescend qu'après une minute sans manque, d'un cran toutes les 10 s.
        int u = track.getUnderrunCount();
        boolean starved = false;
        if (u > underruns) {
            if (!pause && playing) {
                if (targetMs < maxMs) {
                    targetMs = Math.min(maxMs, targetMs + stepMs);
                    raises++;
                    applyTarget();
                }
                lastUnderrun = now;
            }
            underruns = u;
            lastChange = now;
            starved = true;
        } else if (targetMs > minMs && now - lastChange > 10_000 && now - lastUnderrun > 60_000) {
            targetMs = Math.max(minMs, targetMs - stepMs);
            applyTarget();
            lastChange = now;
        }

        // Après un silence du PC, ou un manque alors que les paquets arrivaient réguliers, la réserve est vide :
        // on la remet (silence) à la cible, sinon elle resterait au niveau d'avant et le son manquerait de nouveau.
        // Après un trou du Wi-Fi, non : les paquets retenus arrivent d'un bloc et la remplissent d'eux-mêmes.
        long back = backlog();
        if ((pause || (starved && gap < 40)) && playing) {
            int pad = frames(targetMs) - (int) back;
            if (pad > 0) back += writeSilence(pad);
        }

        // Réserve au-dessus de la cible pendant toute une demi-seconde (horloges du PC et du téléphone
        // légèrement différentes, rafale passée) : le son est joué 0,5 % plus vite jusqu'à revenir à la cible.
        if (playing) {
            winMin = Math.min(winMin, back);
            if (now - winStart >= 500) {
                fast = winMin > frames(targetMs + 5);
                if (fast) speedups++;
                winMin = Long.MAX_VALUE;
                winStart = now;
            }
        }
        byte[] data = pcm;
        int o = off, l = len;
        if (fast && len >= 400) {
            l = shrink(pcm, off, len);
            data = tmp;
            o = 0;
        }

        int n = track.write(data, o, l, AudioTrack.WRITE_NON_BLOCKING);
        if (n > 0) written += n / 4;
        if (n < l) drops++;
        if (!playing && written >= frames(targetMs)) {
            track.play();
            playing = true;
        }
        lastPush = now;
        if (stats) stats(now);
    }

    /** Paquet raccourci de 0,5 % par interpolation linéaire (inaudible), dans {@link #tmp}. */
    private int shrink(byte[] b, int off, int len) {
        int in = len / 4, out = in - Math.max(1, in / 200);
        if (tmp.length < out * 4) tmp = new byte[out * 4];
        double step = (double) (in - 1) / (out - 1);
        for (int i = 0; i < out; i++) {
            double x = i * step;
            int j = (int) x;
            double t = x - j;
            int k = Math.min(j + 1, in - 1);
            for (int c = 0; c < 2; c++) {
                int p0 = off + j * 4 + c * 2, p1 = off + k * 4 + c * 2;
                int s0 = (short) ((b[p0] & 0xff) | b[p0 + 1] << 8), s1 = (short) ((b[p1] & 0xff) | b[p1 + 1] << 8);
                int v = (int) Math.round(s0 + (s1 - s0) * t);
                tmp[i * 4 + c * 2] = (byte) v;
                tmp[i * 4 + c * 2 + 1] = (byte) (v >> 8);
            }
        }
        return out * 4;
    }

    private int writeSilence(int frames) {
        byte[] z = new byte[frames * 4];
        int n = track.write(z, 0, z.length, AudioTrack.WRITE_NON_BLOCKING);
        if (n <= 0) return 0;
        written += n / 4;
        return n / 4;
    }

    /** Mesures : réserve de ZelyTooth, retard total annoncé par Android (Bluetooth compris). */
    private void stats(long now) {
        backlogs.add((int) (backlog() * 1000 / rate));
        if (now - lastStats < 2000) return;
        lastStats = now;
        String total = "?";
        if (track.getTimestamp(ts)) {
            double ms = (written - ts.framePosition) * 1000.0 / rate - (System.nanoTime() - ts.nanoTime) / 1e6;
            total = String.format(Locale.ROOT, "%.0f", ms);
        }
        Collections.sort(backlogs);
        int med = backlogs.isEmpty() ? 0 : backlogs.get(backlogs.size() / 2);
        int max = backlogs.isEmpty() ? 0 : backlogs.get(backlogs.size() - 1);
        backlogs.clear();
        String line = String.format(Locale.ROOT, "%tT %s %d Hz cible %d ms, réserve médiane %d / max %d ms, total jusqu'à l'enceinte %s ms, manques %d, hausses %d, jetés %d, accélérations %d, tampon %d / %d%n",
                System.currentTimeMillis(), wifi ? "wifi" : "usb", rate, targetMs, med, max, total, underruns, raises, drops, speedups, track.getBufferSizeInFrames(), track.getBufferCapacityInFrames());
        try (FileWriter w = new FileWriter("/data/local/tmp/zelytooth-son.txt", true)) { w.write(line); } catch (IOException ignored) { }
    }

    void close() {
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
