package com.primesyntax.zelytooth.server;

import java.io.BufferedReader;
import java.io.InputStreamReader;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;
import java.util.regex.Matcher;
import java.util.regex.Pattern;

/** Description d'un périphérique /dev/input, lue avec « getevent -i » (pas d'ioctl en Java). */
final class Probe {
    static final int KIND_OTHER = 0, KIND_GAMEPAD = 1, KIND_KEYS = 2, KIND_MOUSE = 3;
    /** Nœuds annexes d'une manette (capteurs de mouvement, pavé tactile) : relayés seulement avec leur manette. */
    static final int KIND_MOTION = 4, KIND_TOUCHPAD = 5;
    static final int BUS_USB = 0x03, BUS_BLUETOOTH = 0x05;

    final String path;
    int bus, vendor, product;
    String name = "", uniq = "", phys = "";
    final Set<Integer> keys = new HashSet<>();
    final Set<Integer> rels = new HashSet<>();
    final Set<Integer> props = new HashSet<>();
    /** code, min, max, résolution pour chaque axe absolu. */
    final List<int[]> abs = new ArrayList<>();

    private Probe(String path) { this.path = path; }

    private static final Pattern TYPE = Pattern.compile("^\\s*([A-Z_]+)\\s*\\(([0-9a-fA-F]{4})\\):\\s*(.*)$");
    private static final Pattern ABS = Pattern.compile("([0-9a-fA-F]{4})\\s*:\\s*value\\s+(-?\\d+),\\s*min\\s+(-?\\d+),\\s*max\\s+(-?\\d+)(?:.*?resolution\\s+(-?\\d+))?");
    private static final Pattern HEX = Pattern.compile("\\b[0-9a-fA-F]{4}\\b");
    private static final Pattern QUOTED = Pattern.compile("\"(.*)\"");

    static Probe read(String path) {
        Probe p = new Probe(path);
        Process proc = null;
        try {
            proc = new ProcessBuilder("getevent", "-i", path).redirectErrorStream(true).start();
            BufferedReader r = new BufferedReader(new InputStreamReader(proc.getInputStream(), StandardCharsets.UTF_8));
            String line;
            int section = 0; // 0 entête, 1 events, 2 props
            int type = -1;
            while ((line = r.readLine()) != null) {
                String t = line.trim();
                if (t.isEmpty()) continue;
                if (section == 0) {
                    if (t.startsWith("bus:")) p.bus = hex(t.substring(4));
                    else if (t.startsWith("vendor")) p.vendor = hex(t.substring(6));
                    else if (t.startsWith("product")) p.product = hex(t.substring(7));
                    else if (t.startsWith("name:")) p.name = quoted(t);
                    else if (t.startsWith("location:")) p.phys = quoted(t);
                    else if (t.startsWith("id:")) p.uniq = quoted(t);
                    else if (t.startsWith("events:")) section = 1;
                    else if (t.startsWith("input props:")) section = 2;
                    continue;
                }
                if (t.startsWith("input props:")) { section = 2; continue; }
                if (section == 2) {
                    if (t.contains("ACCELEROMETER")) p.props.add(0x06);
                    Matcher m = HEX.matcher(t);
                    while (m.find()) p.props.add(Integer.parseInt(m.group(), 16));
                    continue;
                }
                Matcher tm = TYPE.matcher(line);
                String rest = t;
                if (tm.matches()) {
                    type = Integer.parseInt(tm.group(2), 16);
                    rest = tm.group(3);
                }
                if (type == 0x03) {
                    Matcher am = ABS.matcher(rest);
                    if (am.find()) {
                        p.abs.add(new int[] {
                                Integer.parseInt(am.group(1), 16),
                                Integer.parseInt(am.group(3)),
                                Integer.parseInt(am.group(4)),
                                am.group(5) != null ? Integer.parseInt(am.group(5)) : 0 });
                    }
                } else if (type == 0x01 || type == 0x02) {
                    Matcher hm = HEX.matcher(rest);
                    while (hm.find()) {
                        int code = Integer.parseInt(hm.group(), 16);
                        (type == 0x01 ? p.keys : p.rels).add(code);
                    }
                }
            }
            proc.waitFor();
        } catch (Exception e) {
            return null;
        } finally {
            if (proc != null) proc.destroy();
        }
        return p.name.isEmpty() && p.bus == 0 ? null : p;
    }

    /** Appareils reçus par le Bluetooth du téléphone (BR/EDR et BLE via uhid) ; USB OTG en bonus. */
    boolean isWireless() { return bus == BUS_BLUETOOTH || bus == BUS_USB; }

    int kind() {
        String n = name.toLowerCase();
        if (props.contains(0x06) || n.contains("motion sensor") || n.contains("accelerometer") || n.endsWith(" imu")) return KIND_MOTION;
        boolean gamepadButtons = false, joystickButtons = false;
        int letters = 0, consumer = 0;
        for (int k : keys) {
            if (k >= 0x130 && k <= 0x13e) gamepadButtons = true;
            if (k >= 0x120 && k <= 0x12f) joystickButtons = true;
            if (k >= 0x220 && k <= 0x223) gamepadButtons = true; // BTN_DPAD_*
            if (k >= 16 && k <= 50) letters++;
            if (k == 113 || k == 114 || k == 115 || k == 158 || k == 163 || k == 164 || k == 165 || k == 172) consumer++;
        }
        boolean hasXY = hasAbs(0x00) && hasAbs(0x01);
        boolean touch = hasAbs(0x35) || keys.contains(0x14a);
        if (gamepadButtons || (joystickButtons && hasXY)) return KIND_GAMEPAD;
        if (rels.contains(0x00) && rels.contains(0x01) && keys.contains(0x110)) return KIND_MOUSE;
        if (touch) return KIND_TOUCHPAD;
        if (letters >= 10 || consumer > 0) return KIND_KEYS;
        return KIND_OTHER;
    }

    static boolean isAux(int kind) { return kind == KIND_MOTION || kind == KIND_TOUCHPAD; }

    /** Même manette physique (les nœuds d'une manette PlayStation partagent fabricant, modèle et adresse). */
    boolean sameDevice(Probe o) { return vendor == o.vendor && product == o.product && uniq.equals(o.uniq); }

    boolean hasAbs(int code) {
        for (int[] a : abs) if (a[0] == code) return true;
        return false;
    }

    private static int hex(String s) {
        try { return Integer.parseInt(s.trim(), 16); } catch (NumberFormatException e) { return 0; }
    }

    private static String quoted(String s) {
        Matcher m = QUOTED.matcher(s);
        return m.find() ? m.group(1) : "";
    }
}
