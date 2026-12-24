package com.primesyntax.zelytooth.server;

import android.bluetooth.BluetoothAdapter;
import android.bluetooth.BluetoothDevice;
import android.content.AttributionSource;
import android.os.Build;

import java.lang.reflect.Method;

/**
 * Batterie lue par la pile Bluetooth d'Android (service batterie GATT des manettes en Bluetooth basse
 * consommation, comme la manette Xbox Series) quand le noyau ne la donne pas au système d'entrée.
 * Droits shell : BLUETOOTH_CONNECT et BLUETOOTH_PRIVILEGED.
 */
final class BtBattery {
    private static BluetoothAdapter adapter;
    private static boolean failed;
    /** Dernière erreur (diagnostic --probe). */
    static String error = "";

    private BtBattery() { }

    private static synchronized BluetoothAdapter adapter() {
        if (adapter != null || failed) return adapter;
        try {
            if (Build.VERSION.SDK_INT >= 31) {
                // BluetoothAdapter crée des Handler sur la boucle principale (jamais exécutée ici : appels synchrones).
                if (android.os.Looper.getMainLooper() == null) {
                    try { android.os.Looper.prepareMainLooper(); } catch (Throwable ignored) { }
                }
                // app_process ne charge pas les modules système (Bluetooth est un module APEX) : on le fait comme une appli.
                try {
                    Method init = Class.forName("android.app.ActivityThread").getDeclaredMethod("initializeMainlineModules");
                    init.setAccessible(true);
                    init.invoke(null);
                } catch (Throwable t) {
                    error = "modules: " + (t.getCause() != null ? t.getCause() : t);
                }
                // Pas de Context dans app_process : on se présente comme le paquet shell (uid 2000).
                AttributionSource src = new AttributionSource.Builder(android.os.Process.myUid())
                        .setPackageName("com.android.shell").build();
                Method create = BluetoothAdapter.class.getDeclaredMethod("createAdapter", AttributionSource.class);
                create.setAccessible(true);
                adapter = (BluetoothAdapter) create.invoke(null, src);
            }
        } catch (Throwable t) {
            Throwable c = t.getCause() != null ? t.getCause() : t;
            error = "createAdapter: " + c;
        }
        if (adapter == null) {
            try { adapter = BluetoothAdapter.getDefaultAdapter(); } catch (Throwable ignored) { }
        }
        if (adapter == null) failed = true;
        return adapter;
    }

    /** Pourcentage (0-100) ou -1. */
    static int level(String mac) {
        if (mac == null || !BluetoothAdapter.checkBluetoothAddress(mac.toUpperCase())) { error = "adresse " + mac; return -1; }
        try {
            BluetoothAdapter a = adapter();
            if (a == null) { error += " / adaptateur absent"; return -1; }
            BluetoothDevice d = a.getRemoteDevice(mac.toUpperCase());
            int v = (int) BluetoothDevice.class.getMethod("getBatteryLevel").invoke(d);
            error = "niveau brut " + v;
            return v >= 0 && v <= 100 ? v : -1;
        } catch (Throwable t) {
            Throwable c = t.getCause() != null ? t.getCause() : t;
            error = c.toString();
            return -1;
        }
    }

    /** Nom affiché de l'appareil Bluetooth (alias choisi sur le téléphone, sinon son nom), ou "". */
    static String name(String mac) {
        if (mac == null || !BluetoothAdapter.checkBluetoothAddress(mac.toUpperCase())) return "";
        try {
            BluetoothAdapter a = adapter();
            if (a == null) return "";
            BluetoothDevice d = a.getRemoteDevice(mac.toUpperCase());
            String n = null;
            try { n = (String) BluetoothDevice.class.getMethod("getAlias").invoke(d); } catch (Throwable ignored) { }
            if (n == null || n.isEmpty()) n = d.getName();
            return n == null ? "" : n;
        } catch (Throwable t) {
            return "";
        }
    }
}
