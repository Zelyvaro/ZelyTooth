package com.primesyntax.zelytooth.server;

import android.os.Build;
import android.view.InputDevice;

import java.lang.reflect.Method;
import java.util.List;

/**
 * Pont vers le service d'entrée d'Android (droits shell, pas de Context) : batterie et lumières des manettes,
 * avec les API publiques d'Android 12+ (InputDevice.getBatteryState, LightsManager) appelées hors d'une appli.
 */
final class Inputs {
    private static Object global; // InputManagerGlobal (Android 14+) ou InputManager (avant)

    private Inputs() { }

    private static synchronized Object global() throws Exception {
        if (global != null) return global;
        try {
            global = Class.forName("android.hardware.input.InputManagerGlobal").getMethod("getInstance").invoke(null);
        } catch (ClassNotFoundException e) {
            global = Class.forName("android.hardware.input.InputManager").getMethod("getInstance").invoke(null);
        }
        return global;
    }

    /** Appareil Android correspondant au nœud evdev (fabricant, produit, nom, adresse Bluetooth). */
    static InputDevice find(Probe p) {
        try {
            Object g = global();
            int[] ids = (int[]) g.getClass().getMethod("getInputDeviceIds").invoke(g);
            Method get = g.getClass().getMethod("getInputDevice", int.class);
            // Android regroupe les nœuds d'une même manette (manette, capteurs, pavé) en un seul appareil.
            InputDevice byName = null, any = null;
            for (int id : ids) {
                InputDevice d = (InputDevice) get.invoke(g, id);
                if (d == null || d.getVendorId() != p.vendor || d.getProductId() != p.product) continue;
                String addr = bluetoothAddress(d);
                if (addr != null && !p.uniq.isEmpty() && addr.equalsIgnoreCase(p.uniq)) return d;
                if (byName == null && d.getName().equals(p.name)) byName = d;
                if (any == null) any = d;
            }
            return byName != null ? byName : any;
        } catch (Throwable t) {
            return null;
        }
    }

    private static String bluetoothAddress(InputDevice d) {
        try {
            return (String) InputDevice.class.getMethod("getBluetoothAddress").invoke(d);
        } catch (Throwable t) {
            return null;
        }
    }

    /**
     * Batterie : pourcentage (0-100, -1 inconnu) et état (BatteryState.STATUS_*). D'abord le système d'entrée
     * (pilotes qui la remontent : DualShock, DualSense, Switch…), sinon la pile Bluetooth (adresse = uniq).
     */
    static int[] battery(InputDevice d, String mac) {
        if (d != null && Build.VERSION.SDK_INT >= 31) {
            try {
                android.hardware.BatteryState b = d.getBatteryState();
                if (b != null && b.isPresent()) {
                    float c = b.getCapacity();
                    if (!Float.isNaN(c)) return new int[] { Math.round(c * 100), b.getStatus() };
                }
            } catch (Throwable ignored) { }
        }
        int level = BtBattery.level(mac);
        // La pile Bluetooth ne dit pas si la manette charge : état « inconnu ».
        return new int[] { level, level >= 0 ? 1 : 0 };
    }

    /** Lumières pilotables : [0] barre lumineuse RVB, [1] LED joueur. */
    static boolean[] lights(InputDevice d) {
        boolean[] r = new boolean[2];
        if (d == null || Build.VERSION.SDK_INT < 31) return r;
        try {
            for (android.hardware.lights.Light l : d.getLightsManager().getLights()) {
                if (l.getType() == android.hardware.lights.Light.LIGHT_TYPE_PLAYER_ID) r[1] = true;
                else if (l.hasRgbControl()) r[0] = true;
            }
        } catch (Throwable ignored) { }
        return r;
    }

    /** Session de lumières tenue tant que la manette est relayée (Android rétablit les couleurs à la fermeture). */
    static final class LightSession {
        private final InputDevice device;
        private Object session;

        LightSession(InputDevice device) { this.device = device; }

        /** color = 0xRRGGBB (ou -1 : ne pas toucher), brightness 0-100, player 0 (ne pas toucher) ou 1-4. */
        void apply(int color, int brightness, int player) {
            if (device == null || Build.VERSION.SDK_INT < 31) return;
            try {
                android.hardware.lights.LightsManager lm = device.getLightsManager();
                List<android.hardware.lights.Light> lights = lm.getLights();
                android.hardware.lights.LightsRequest.Builder req = new android.hardware.lights.LightsRequest.Builder();
                int n = 0;
                for (android.hardware.lights.Light l : lights) {
                    if (l.getType() == android.hardware.lights.Light.LIGHT_TYPE_PLAYER_ID) {
                        if (player <= 0) continue;
                        req.addLight(l, new android.hardware.lights.LightState.Builder().setPlayerId(player).build());
                        n++;
                    } else if (l.hasRgbControl() && color >= 0) {
                        int alpha = Math.round(Math.max(0, Math.min(100, brightness)) * 2.55f);
                        int argb = (alpha << 24) | (color & 0xFFFFFF);
                        req.addLight(l, new android.hardware.lights.LightState.Builder().setColor(argb).build());
                        n++;
                    }
                }
                if (n == 0) return;
                if (session == null) session = lm.openSession();
                ((android.hardware.lights.LightsManager.LightsSession) session).requestLights(req.build());
            } catch (Throwable t) {
                System.err.println("zelytooth: lumières : " + t);
            }
        }

        void close() {
            try {
                if (session != null) ((android.hardware.lights.LightsManager.LightsSession) session).close();
            } catch (Throwable ignored) { }
            session = null;
        }
    }

    /** Diagnostic : « app_process … Server --probe ». */
    static void dump() {
        String[] list = new java.io.File("/dev/input").list();
        if (list == null) return;
        for (String n : list) {
            if (!n.startsWith("event")) continue;
            Probe p = Probe.read("/dev/input/" + n);
            if (p == null || !p.isWireless()) continue;
            InputDevice d = find(p);
            int[] b = battery(d, p.uniq);
            boolean[] l = lights(d);
            System.out.println(n + " " + p.name + " kind=" + p.kind() + " android=" + (d == null ? "-" : d.getId())
                    + " batterie=" + b[0] + "% état=" + b[1] + " rvb=" + l[0] + " joueur=" + l[1] + " bt=[" + p.uniq + "] " + BtBattery.error);
        }
    }
}
