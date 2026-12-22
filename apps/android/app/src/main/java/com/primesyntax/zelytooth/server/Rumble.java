package com.primesyntax.zelytooth.server;

import android.os.Build;

import java.io.File;
import java.io.FileOutputStream;
import java.io.InputStream;
import java.io.OutputStream;
import java.util.zip.ZipEntry;
import java.util.zip.ZipFile;

/**
 * Vibrations des manettes (EV_FF). La bibliothèque C est dans l'APK (lib/&lt;abi&gt;/libzelytooth.so) :
 * app_process ne sait pas la charger depuis l'APK, on l'extrait donc à côté, dans /data/local/tmp.
 */
final class Rumble {
    private static boolean tried, ready;

    static synchronized boolean available() {
        if (!tried) {
            tried = true;
            ready = load();
        }
        return ready;
    }

    private static boolean load() {
        String apk = System.getProperty("java.class.path", "");
        File dir = new File("/data/local/tmp/zelytooth-lib");
        try (ZipFile zip = new ZipFile(apk.split(":")[0])) {
            for (String abi : Build.SUPPORTED_ABIS) {
                ZipEntry e = zip.getEntry("lib/" + abi + "/libzelytooth.so");
                if (e == null) continue;
                dir.mkdirs();
                File tmp = new File(dir, "libzelytooth.so.tmp"), lib = new File(dir, "libzelytooth.so");
                try (InputStream in = zip.getInputStream(e); OutputStream out = new FileOutputStream(tmp)) {
                    byte[] b = new byte[16384];
                    int n;
                    while ((n = in.read(b)) > 0) out.write(b, 0, n);
                }
                if (!tmp.renameTo(lib)) return false;
                System.load(lib.getAbsolutePath());
                return true;
            }
        } catch (Throwable t) {
            System.err.println("zelytooth: vibrations indisponibles : " + t);
        }
        return false;
    }

    static native int open(String path);

    static native int set(int fd, int effect, int strong, int weak);

    static native void close(int fd);

    private Rumble() { }
}
