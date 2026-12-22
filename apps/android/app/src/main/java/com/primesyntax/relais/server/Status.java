package com.primesyntax.relais.server;

import java.util.List;
import java.util.concurrent.ExecutorService;
import java.util.concurrent.Executors;
import java.util.concurrent.TimeUnit;

/** Informe l'appli du téléphone (diffusion réservée au shell via la permission DUMP). */
final class Status {
    static final String ACTION = "com.primesyntax.relais.STATUS";
    static final String PACKAGE = "com.primesyntax.relais";

    private static final ExecutorService EXEC = Executors.newSingleThreadExecutor(r -> {
        Thread t = new Thread(r, "relais-status");
        t.setDaemon(true);
        t.setPriority(Thread.MIN_PRIORITY);
        return t;
    });

    private Status() {}

    static void send(boolean pc, List<String> devices) {
        StringBuilder sb = new StringBuilder();
        if (devices != null) for (String d : devices) {
            if (sb.length() > 0) sb.append('\n');
            sb.append(d);
        }
        final String list = sb.toString();
        EXEC.execute(() -> {
            try {
                Process p = new ProcessBuilder("am", "broadcast", "-a", ACTION, "-p", PACKAGE, "-f", "0x20",
                        "--ez", "pc", String.valueOf(pc), "--es", "devices", list, "--el", "at",
                        String.valueOf(System.currentTimeMillis()))
                        .redirectErrorStream(true).start();
                byte[] sink = new byte[512];
                while (p.getInputStream().read(sink) >= 0) { /* vide la sortie de am */ }
                p.waitFor(5, TimeUnit.SECONDS);
                p.destroy();
            } catch (Exception ignored) { }
        });
    }

    static void drain() {
        EXEC.shutdown();
        try { EXEC.awaitTermination(3, TimeUnit.SECONDS); } catch (InterruptedException ignored) { }
    }
}
