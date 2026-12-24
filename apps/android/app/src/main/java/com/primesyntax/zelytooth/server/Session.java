package com.primesyntax.zelytooth.server;

import android.os.Build;
import android.os.Process;
import android.view.InputDevice;

import org.json.JSONArray;
import org.json.JSONException;
import org.json.JSONObject;

import java.io.DataInputStream;
import java.io.File;
import java.io.FileDescriptor;
import java.io.FileInputStream;
import java.io.Closeable;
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
 *  2 ADD     u16 id, u8 type, u16 vendor, u16 product, str nom, str uniq,
 *            u16 nAbs × (u16 code, i32 min, i32 max, i32 résolution), u16 nKeys × u16 code
 *  3 REMOVE  u16 id
 *  4 FRAME   u16 id, u16 n × (u16 type, u16 code, i32 valeur)   — un paquet par EV_SYN, envoyé aussitôt
 *  5 GRAB    u16 id, u8 exclusif (1 = le téléphone ne voit plus l'appareil)
 *  7 BATTERY u16 id, i8 pourcentage (-1 inconnu), u8 état (BatteryState.STATUS_* : 2 en charge, 3 décharge, 5 pleine)
 *  8 CAPS    u16 id, u8 drapeaux (1 barre lumineuse RVB, 2 LED joueur)
 *  9 EDIT    str clé, str JSON partiel — réglage changé dans l'appli du téléphone
 * Du PC vers le téléphone :
 *  6 RUMBLE   u16 id, u8 moteur fort, u8 moteur faible (0-255)
 * 10 SETTINGS u16 id, str JSON complet — réglages de la manette (le PC les garde, le téléphone applique les lumières)
 * 12 SPEAKER str nom — enceinte / casque Bluetooth où part la musique du téléphone ("" = aucun)
 * Du PC vers le téléphone, son du PC à jouer sur cette enceinte :
 * 13 AUDIO_START u32 fréquence (PCM 16 bits stéréo)
 * 14 AUDIO       échantillons, 10 ms par paquet
 * 15 AUDIO_STOP  vide
 * Dans les deux sens, en Wi-Fi :
 * 11 PING     vide, toutes les secondes ; 5 s sans rien reçu = liaison perdue
 */
final class Session {
    static final int PROTO = 4;
    static final int MSG_HELLO = 1, MSG_ADD = 2, MSG_REMOVE = 3, MSG_FRAME = 4, MSG_GRAB = 5, MSG_RUMBLE = 6,
            MSG_BATTERY = 7, MSG_CAPS = 8, MSG_EDIT = 9, MSG_SETTINGS = 10, MSG_PING = 11,
            MSG_SPEAKER = 12, MSG_AUDIO_START = 13, MSG_AUDIO = 14, MSG_AUDIO_STOP = 15;
    /** Réglages modifiés dans l'appli : un fichier JSON par changement, lu puis effacé ici. */
    static final File EDITS = new File("/sdcard/Android/data/" + Status.PACKAGE + "/files/edits");
    /** _IOW('E', 0x90, int) */
    static final int EVIOCGRAB = 0x40044590;

    private final Closeable socket;
    private final InputStream in;
    private final OutputStream out;
    private final boolean wifi;
    private final String version;
    private final Object writeLock = new Object();
    private final Map<String, Dev> devices = new HashMap<>();
    private final Set<String> ignored = new HashSet<>();
    /** Capteurs / pavé tactile dont la manette n'est pas (encore) relayée. */
    private final Map<String, Probe> waiting = new HashMap<>();
    private volatile boolean running = true;
    private int nextId = 1;
    private String speaker = null;
    private volatile AudioOut audio;

    private static final class Dev {
        int id;
        Probe probe;
        FileInputStream in;
        Thread thread;
        int rumbleFd = -1, effect = -1;
        // Manettes : appareil Android correspondant (batterie, lumières) et réglages reçus du PC.
        long added = System.currentTimeMillis();
        InputDevice android;
        Inputs.LightSession lights;
        int battery = -1, batteryStatus = 0, caps = -1;
        JSONObject settings;

        String key() {
            return String.format("%04x:%04x:%s", probe.vendor, probe.product, probe.uniq.isEmpty() ? probe.phys : probe.uniq);
        }
    }
    private volatile boolean appDirty = true;

    Session(InputStream in, OutputStream out, Closeable socket, String version, boolean wifi) {
        this.in = in;
        this.out = out;
        this.socket = socket;
        this.version = version;
        this.wifi = wifi;
    }

    void run() throws IOException {
        ByteBuffer hello = buf(64);
        hello.putShort((short) PROTO);
        str(hello, version);
        str(hello, (Build.MANUFACTURER + " " + Build.MODEL).trim());
        send(MSG_HELLO, hello);

        // Messages du PC (vibrations). Fin du flux = PC déconnecté.
        Thread watch = new Thread(() -> {
            try {
                DataInputStream in = new DataInputStream(this.in);
                byte[] h = new byte[5];
                byte[] b = new byte[4096];
                while (true) {
                    in.readFully(h);
                    int len = (h[1] & 0xff) | (h[2] & 0xff) << 8 | (h[3] & 0xff) << 16 | (h[4] & 0xff) << 24;
                    if (len < 0 || len > 4096) break;
                    in.readFully(b, 0, len);
                    if (h[0] == MSG_AUDIO) {
                        AudioOut a = audio;
                        if (a != null) try { a.push(b, 0, len); } catch (RuntimeException ignored) { }
                    }
                    else if (h[0] == MSG_RUMBLE && len >= 4) rumble((b[0] & 0xff) | (b[1] & 0xff) << 8, b[2] & 0xff, b[3] & 0xff);
                    else if (h[0] == MSG_SETTINGS && len >= 4) settings(java.util.Arrays.copyOf(b, len));
                    else if (h[0] == MSG_AUDIO_START && len >= 4) startAudio((b[0] & 0xff) | (b[1] & 0xff) << 8 | (b[2] & 0xff) << 16 | (b[3] & 0xff) << 24);
                    else if (h[0] == MSG_AUDIO_STOP) stopAudio();
                }
            } catch (IOException ignored) { }
            running = false;
        }, "zelytooth-watch");
        watch.setDaemon(true);
        watch.start();

        long tick = 0;
        while (running) {
            scan();
            readEdits();
            if (tick % 3 == 0) refreshPads(tick % 12 == 0);
            if (tick % 3 == 1) refreshSpeaker();
            if (appDirty) { appDirty = false; Status.send(true, names(), padsJson()); }
            else if (wifi && tick % 25 == 0) Status.keepAlive(); // l'appli sait que la session tourne toujours
            if (wifi && tick % 2 == 0) send(MSG_PING, buf(0));
            tick++;
            try { Thread.sleep(400); } catch (InterruptedException e) { break; }
        }
        synchronized (devices) {
            for (Dev d : devices.values()) closeQuietly(d);
            devices.clear();
        }
        stopAudio();
        try { socket.close(); } catch (IOException ignored) { }
    }

    /** Enceinte Bluetooth du téléphone : le PC peut y envoyer son son. */
    private void refreshSpeaker() {
        String now = AudioOut.bluetoothOutput();
        if (now.equals(speaker)) return;
        speaker = now;
        ByteBuffer b = buf(8 + now.length() * 4);
        str(b, now);
        send(MSG_SPEAKER, b);
    }

    private synchronized void startAudio(int rate) {
        if (audio != null && audio.rate() == rate) return;
        stopAudio();
        if (rate < 8000 || rate > 192000) return;
        try { audio = new AudioOut(rate, wifi); } catch (Throwable t) { System.err.println("son : " + t); audio = null; }
    }

    private synchronized void stopAudio() {
        AudioOut a = audio;
        audio = null;
        if (a != null) a.close();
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
            waiting.keySet().retainAll(now);
            List<Probe> found = new ArrayList<>();
            for (String path : now) {
                if (devices.containsKey(path) || ignored.contains(path)) continue;
                Probe p = waiting.remove(path);
                if (p == null) p = Probe.read(path);
                if (p == null || !p.isWireless() || p.kind() == Probe.KIND_OTHER) { ignored.add(path); continue; }
                found.add(p);
            }
            // Les manettes d'abord : leurs capteurs et pavé tactile ne partent qu'avec elles.
            found.sort((a, b) -> Boolean.compare(Probe.isAux(a.kind()), Probe.isAux(b.kind())));
            for (Probe p : found) {
                String path = p.path;
                if (Probe.isAux(p.kind()) && !hasPadFor(p)) { waiting.put(path, p); continue; }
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
                d.thread = new Thread(() -> pump(d), "zelytooth-" + d.id);
                d.thread.setPriority(Thread.MAX_PRIORITY);
                d.thread.start();
                changed = true;
            }
        }
        if (changed) appDirty = true;
    }

    /**
     * Manettes : retrouve l'appareil Android (il apparaît un peu après le nœud evdev), annonce ce qu'il sait
     * piloter, et relève la batterie toutes les ~5 s.
     */
    private void refreshPads(boolean batteryNow) {
        List<Dev> pads = new ArrayList<>();
        synchronized (devices) {
            for (Dev d : devices.values()) if (d.probe.kind() == Probe.KIND_GAMEPAD) pads.add(d);
        }
        for (Dev d : pads) {
            boolean fresh = false;
            if (d.android == null && System.currentTimeMillis() - d.added < 60_000) {
                d.android = Inputs.find(d.probe);
                if (d.android != null) {
                    fresh = true;
                    boolean[] l = Inputs.lights(d.android);
                    d.caps = (l[0] ? 1 : 0) | (l[1] ? 2 : 0);
                    ByteBuffer b = buf(3);
                    b.putShort((short) d.id).put((byte) d.caps);
                    send(MSG_CAPS, b);
                    applyLights(d);
                    appDirty = true;
                }
            }
            if (!(batteryNow || fresh)) continue;
            int[] bat = Inputs.battery(d.android, d.probe.uniq);
            if (bat[0] == d.battery && bat[1] == d.batteryStatus) continue;
            d.battery = bat[0];
            d.batteryStatus = bat[1];
            ByteBuffer b = buf(4);
            b.putShort((short) d.id).put((byte) d.battery).put((byte) d.batteryStatus);
            send(MSG_BATTERY, b);
            appDirty = true;
        }
    }

    /** Réglages envoyés par le PC : on applique les lumières et on prévient l'appli. */
    private void settings(byte[] b) {
        ByteBuffer r = ByteBuffer.wrap(b).order(ByteOrder.LITTLE_ENDIAN);
        int id = r.getShort() & 0xffff;
        int n = r.getShort() & 0xffff;
        if (n > r.remaining()) return;
        String json = new String(b, r.position(), n, StandardCharsets.UTF_8);
        Dev d = byId(id);
        if (d == null) return;
        try {
            d.settings = new JSONObject(json);
        } catch (JSONException e) {
            return;
        }
        applyLights(d);
        appDirty = true;
    }

    private void applyLights(Dev d) {
        JSONObject s = d.settings;
        if (s == null || d.android == null || d.caps <= 0) return;
        int color = -1;
        String c = s.optString("color", "");
        if (c.matches("#[0-9a-fA-F]{6}")) color = Integer.parseInt(c.substring(1), 16);
        int player = s.optInt("player", 0);
        if (color < 0 && player <= 0) return;
        if (d.lights == null) d.lights = new Inputs.LightSession(d.android);
        d.lights.apply(color, s.optInt("brightness", 100), player);
    }

    /** Changements faits dans l'appli du téléphone → PC (qui les garde et renvoie les réglages complets). */
    private void readEdits() {
        File[] files = EDITS.listFiles((dir, name) -> name.endsWith(".json"));
        if (files == null || files.length == 0) return;
        java.util.Arrays.sort(files, (a, b) -> a.getName().compareTo(b.getName()));
        for (File f : files) {
            try {
                byte[] data = java.nio.file.Files.readAllBytes(f.toPath());
                JSONObject o = new JSONObject(new String(data, StandardCharsets.UTF_8));
                String key = o.getString("key");
                String set = o.getJSONObject("set").toString();
                byte[] k = key.getBytes(StandardCharsets.UTF_8), v = set.getBytes(StandardCharsets.UTF_8);
                ByteBuffer b = buf(4 + k.length + v.length);
                str(b, key);
                str(b, set);
                send(MSG_EDIT, b);
            } catch (Exception e) {
                System.err.println("zelytooth: réglage illisible : " + e);
            }
            //noinspection ResultOfMethodCallIgnored
            f.delete();
        }
    }

    /** État des manettes pour l'appli du téléphone. */
    private String padsJson() {
        JSONArray a = new JSONArray();
        synchronized (devices) {
            List<Dev> list = new ArrayList<>(devices.values());
            list.sort((x, y) -> Integer.compare(x.id, y.id));
            for (Dev d : list) {
                if (d.probe.kind() != Probe.KIND_GAMEPAD) continue;
                try {
                    JSONObject o = new JSONObject();
                    o.put("key", d.key());
                    o.put("name", d.probe.name);
                    o.put("battery", d.battery);
                    o.put("status", d.batteryStatus);
                    o.put("rgb", d.caps > 0 && (d.caps & 1) != 0);
                    o.put("playerLed", d.caps > 0 && (d.caps & 2) != 0);
                    if (d.settings != null) o.put("settings", d.settings);
                    a.put(o);
                } catch (JSONException ignored) { }
            }
        }
        return a.toString();
    }

    private Dev byId(int id) {
        synchronized (devices) {
            for (Dev x : devices.values()) if (x.id == id) return x;
        }
        return null;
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
                    // KEY, REL, ABS et l'horodatage des capteurs (MSC_TIMESTAMP)
                    if (type != 0x01 && type != 0x02 && type != 0x03 && !(type == 0x04 && code == 0x05)) continue;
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
            System.err.println("zelytooth: exclusivité impossible : " + t);
        }
        return false;
    }

    private boolean hasPadFor(Probe aux) {
        for (Dev d : devices.values())
            if (d.probe.kind() == Probe.KIND_GAMEPAD && d.probe.sameDevice(aux)) return true;
        return false;
    }

    /** Vibration demandée par le jeu sur le PC (valeurs XInput 0-255 → 0-65535). */
    private void rumble(int id, int strong, int weak) {
        Dev d = null;
        synchronized (devices) {
            for (Dev x : devices.values()) if (x.id == id) { d = x; break; }
        }
        if (d == null || !Rumble.available()) return;
        synchronized (d) {
            if (d.rumbleFd < 0) {
                if (strong == 0 && weak == 0) return;
                d.rumbleFd = Rumble.open(d.probe.path);
                if (d.rumbleFd < 0) return;
            }
            d.effect = Rumble.set(d.rumbleFd, d.effect, strong * 257, weak * 257);
        }
    }

    private List<String> names() {
        List<String> l = new ArrayList<>();
        synchronized (devices) {
            for (Dev d : devices.values()) if (!Probe.isAux(d.probe.kind())) l.add(d.probe.kind() + ":" + d.probe.name);
        }
        return l;
    }

    private void sendAdd(Dev d) {
        Probe p = d.probe;
        ByteBuffer b = buf(64 + p.name.length() * 3 + p.uniq.length() * 3 + p.phys.length() * 3 + p.abs.size() * 14 + p.keys.size() * 2);
        b.putShort((short) d.id);
        b.put((byte) p.kind());
        b.putShort((short) p.vendor);
        b.putShort((short) p.product);
        str(b, p.name);
        str(b, p.uniq.isEmpty() ? p.phys : p.uniq);
        b.putShort((short) p.abs.size());
        for (int[] a : p.abs) b.putShort((short) a[0]).putInt(a[1]).putInt(a[2]).putInt(a[3]);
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
        synchronized (d) {
            if (d.rumbleFd >= 0) Rumble.close(d.rumbleFd); // ferme et arrête les vibrations en cours
            d.rumbleFd = -1;
        }
        if (d.lights != null) d.lights.close(); // Android rend ses couleurs à la manette
        d.lights = null;
        if (d.thread != null) d.thread.interrupt();
    }
}
