package com.primesyntax.relais.server;

import android.net.LocalSocket;
import android.os.Build;
import android.os.Process;

import java.io.File;
import java.io.FileDescriptor;
import java.io.FileInputStream;
import java.io.IOException;
import java.io.InputStream;
import java.io.OutputStream;
import java.lang.reflect.Method;
import java.nio.ByteBuffer;
import java.nio.ByteOrder;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashMap;
import java.util.HashSet;
import java.util.List;
import java.util.Map;
import java.util.Set;

/**
 * Une connexion avec le PC. Protocole (petit-boutiste) : [u8 type][u32 taille][contenu].
 *  1 HELLO   u16 proto, str version, str modèle
 *  2 ADD     u16 id, u8 type, u16 vendor, u16 product, str nom, str uniq, u16 nAbs × (u16 code, i32 min, i32 max),
 *            u16 nKeys × u16 code
 *  3 REMOVE  u16 id
 *  4 FRAME   u16 id, u16 n × (u16 type, u16 code, i32 valeur)   — un paquet par EV_SYN, envoyé aussitôt
 *  5 GRAB    u16 id, u8 exclusif (1 = le téléphone ne voit plus l'appareil)
 */
final class Session {
    static final int PROTO = 1;
    static final int MSG_HELLO = 1, MSG_ADD = 2, MSG_REMOVE = 3, MSG_FRAME = 4, MSG_GRAB = 5;
    /** _IOW('E', 0x90, int) */
    static final int EVIOCGRAB = 0x40044590;

    private final LocalSocket socket;
    private final OutputStream out;
    private final String version;
    private final Object writeLock = new Object();
    private final Map<String, Dev> devices = new HashMap<>();
    private final Set<String> ignored = new HashSet<>();
    private volatile boolean running = true;
    private int nextId = 1;

    private static final class Dev {
        int id;
        Probe probe;
        FileInputStream in;
        Thread thread;
    }

    Session(LocalSocket socket, String version) throws IOException {
        this.socket = socket;
        this.out = socket.getOutputStream();
        this.version = version;
    }

    void run() throws IOException {
        ByteBuffer hello = buf(64);
        hello.putShort((short) PROTO);
        str(hello, version);
        str(hello, (Build.MANUFACTURER + " " + Build.MODEL).trim());
        send(MSG_HELLO, hello);

        // Le PC n'envoie rien pour l'instant : une lecture qui renvoie -1 = PC déconnecté.
        Thread watch = new Thread(() -> {
            try {
                InputStream in = socket.getInputStream();
                byte[] b = new byte[64];
                while (in.read(b) >= 0) { /* réservé (vibrations) */ }
            } catch (IOException ignored) { }
            running = false;
        }, "relais-watch");
        watch.setDaemon(true);
        watch.start();

        Status.send(true, names());
        while (running) {
            scan();
            try { Thread.sleep(400); } catch (InterruptedException e) { break; }
        }
        synchronized (devices) {
            for (Dev d : devices.values()) closeQuietly(d);
            devices.clear();
        }
        try { socket.close(); } catch (IOException ignored) { }
    }

    /** Branchements / débranchements Bluetooth : on compare la liste de /dev/input. */
    private void scan() {
        String[] list = new File("/dev/input").list();
        Set<String> now = new HashSet<>();
        if (list != null) for (String n : list) if (n.startsWith("event")) now.add("/dev/input/" + n);

        boolean changed = false;
        synchronized (devices) {
            for (String path : new ArrayList<>(devices.keySet())) {
                if (!now.contains(path)) {
                    Dev d = devices.remove(path);
                    closeQuietly(d);
                    sendRemove(d.id);
                    changed = true;
                }
            }
            ignored.retainAll(now);
            for (String path : now) {
                if (devices.containsKey(path) || ignored.contains(path)) continue;
                Probe p = Probe.read(path);
                if (p == null || !p.isWireless() || p.kind() == Probe.KIND_OTHER) { ignored.add(path); continue; }
                Dev d = new Dev();
                d.id = nextId++;
                d.probe = p;
                try {
                    d.in = new FileInputStream(path);
                } catch (IOException e) {
                    ignored.add(path);
                    continue;
                }
                boolean grabbed = grab(d.in);
                devices.put(path, d);
                sendAdd(d);
                sendGrab(d.id, grabbed);
                d.thread = new Thread(() -> pump(d), "relais-" + d.id);
                d.thread.setPriority(Thread.MAX_PRIORITY);
                d.thread.start();
                changed = true;
            }
        }
        if (changed) Status.send(true, names());
    }

    /** Lecture des struct input_event et envoi d'un paquet par EV_SYN/SYN_REPORT. */
    private void pump(Dev d) {
        try { Process.setThreadPriority(Process.THREAD_PRIORITY_URGENT_DISPLAY); } catch (Throwable ignored) { }
        final int size = Process.is64Bit() ? 24 : 16;
        final int off = size - 8;
        byte[] raw = new byte[size * 64];
        ByteBuffer rb = ByteBuffer.wrap(raw).order(ByteOrder.nativeOrder());
        ByteBuffer frame = buf(8 + 8 * 256);
        frame.putShort((short) d.id).putShort((short) 0);
        int count = 0;
        try {
            while (running) {
                int n = d.in.read(raw);
                if (n <= 0) break;
                for (int pos = 0; pos + size <= n; pos += size) {
                    int type = rb.getShort(pos + off) & 0xffff;
                    int code = rb.getShort(pos + off + 2) & 0xffff;
                    int value = rb.getInt(pos + off + 4);
                    if (type == 0x00) { // EV_SYN
                        if (code == 0 && count > 0) {
                            frame.putShort(2, (short) count);
                            sendRaw(MSG_FRAME, frame);
                        }
                        frame.clear();
                        frame.putShort((short) d.id).putShort((short) 0);
                        count = 0;
                        continue;
                    }
                    if (type != 0x01 && type != 0x02 && type != 0x03) continue; // KEY, REL, ABS
                    if (count >= 256) continue;
                    frame.putShort((short) type).putShort((short) code).putInt(value);
                    count++;
                }
            }
        } catch (IOException ignored) {
            // appareil débranché : scan() s'en occupe
        }
    }

    private static boolean grab(FileInputStream in) {
        try {
            FileDescriptor fd = in.getFD();
            for (Method m : Class.forName("android.system.Os").getMethods()) {
                if (!m.getName().equals("ioctlInt")) continue;
                Class<?>[] p = m.getParameterTypes();
                if (p.length == 2) {
                    m.invoke(null, fd, EVIOCGRAB);
                    return true;
                }
                if (p.length == 3) {
                    Object ref = Class.forName("android.system.Int32Ref").getConstructor(int.class).newInstance(1);
                    m.invoke(null, fd, EVIOCGRAB, ref);
                    return true;
                }
            }
        } catch (Throwable t) {
            System.err.println("relais: exclusivité impossible : " + t);
        }
        return false;
    }

    private List<String> names() {
        List<String> l = new ArrayList<>();
        synchronized (devices) {
            for (Dev d : devices.values()) l.add(d.probe.kind() + ":" + d.probe.name);
        }
        return l;
    }

    private void sendAdd(Dev d) {
        Probe p = d.probe;
        ByteBuffer b = buf(64 + p.name.length() * 3 + p.uniq.length() * 3 + p.abs.size() * 10 + p.keys.size() * 2);
        b.putShort((short) d.id);
        b.put((byte) p.kind());
        b.putShort((short) p.vendor);
        b.putShort((short) p.product);
        str(b, p.name);
        str(b, p.uniq.isEmpty() ? p.phys : p.uniq);
        b.putShort((short) p.abs.size());
        for (int[] a : p.abs) b.putShort((short) a[0]).putInt(a[1]).putInt(a[2]);
        b.putShort((short) p.keys.size());
        for (int k : p.keys) b.putShort((short) k);
        send(MSG_ADD, b);
    }

    private void sendRemove(int id) {
        ByteBuffer b = buf(2);
        b.putShort((short) id);
        send(MSG_REMOVE, b);
    }

    private void sendGrab(int id, boolean grabbed) {
        ByteBuffer b = buf(3);
        b.putShort((short) id).put((byte) (grabbed ? 1 : 0));
        send(MSG_GRAB, b);
    }

    private void send(int type, ByteBuffer payload) { sendRaw(type, payload); }

    /** Un seul write() par message (en-tête + contenu) : pas de Nagle côté socket locale. */
    private void sendRaw(int type, ByteBuffer payload) {
        int len = payload.position();
        byte[] msg = new byte[5 + len];
        msg[0] = (byte) type;
        msg[1] = (byte) len;
        msg[2] = (byte) (len >> 8);
        msg[3] = (byte) (len >> 16);
        msg[4] = (byte) (len >> 24);
        System.arraycopy(payload.array(), 0, msg, 5, len);
        synchronized (writeLock) {
            try {
                out.write(msg);
            } catch (IOException e) {
                running = false;
            }
        }
    }

    private static ByteBuffer buf(int cap) { return ByteBuffer.allocate(cap).order(ByteOrder.LITTLE_ENDIAN); }

    private static void str(ByteBuffer b, String s) {
        byte[] u = s.getBytes(StandardCharsets.UTF_8);
        int n = Math.min(u.length, 1000);
        b.putShort((short) n);
        b.put(u, 0, n);
    }

    private static void closeQuietly(Dev d) {
        if (d == null) return;
        try { d.in.close(); } catch (IOException ignored) { }
        if (d.thread != null) d.thread.interrupt();
    }
}
