package com.primesyntax.zelytooth;

import android.Manifest;
import android.app.PendingIntent;
import android.content.BroadcastReceiver;
import android.content.ContentResolver;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.net.ConnectivityManager;
import android.net.Network;
import android.net.NetworkCapabilities;
import android.net.NetworkRequest;
import android.os.Build;
import android.provider.Settings;

/**
 * Mode sans fil : le PC lance le service par le débogage sans fil d'Android, puis lit les manettes par le Wi-Fi.
 * Android coupe ce débogage au redémarrage et à chaque perte du Wi-Fi ; l'appli le rallume (droit
 * WRITE_SECURE_SETTINGS, accordé par le PC la première fois que le téléphone est branché en USB).
 */
public final class Wireless extends BroadcastReceiver {
    static final String PREF = "wifi";
    private static final String KEY = "adb_wifi_enabled";

    /** Démarrage du téléphone, mise à jour de l'appli, Wi-Fi retrouvé. */
    @Override
    public void onReceive(Context context, Intent intent) {
        ensure(context);
    }

    static boolean allowed(Context c) {
        return c.checkSelfPermission(Manifest.permission.WRITE_SECURE_SETTINGS) == PackageManager.PERMISSION_GRANTED;
    }

    static boolean wanted(Context c) {
        return prefs(c).getBoolean(PREF, true);
    }

    static boolean active(Context c) {
        return Settings.Global.getInt(c.getContentResolver(), KEY, 0) == 1;
    }

    static void set(Context c, boolean on) {
        prefs(c).edit().putBoolean(PREF, on).apply();
        if (on) { ensure(c); return; }
        watch(c, false);
        if (allowed(c)) try { Settings.Global.putInt(c.getContentResolver(), KEY, 0); } catch (SecurityException ignored) { }
    }

    /** Rallume le débogage sans fil si le téléphone est sur un Wi-Fi ; Android demande une fois par réseau. */
    static void ensure(Context c) {
        if (!allowed(c) || !wanted(c)) return;
        watch(c, true);
        if (!onWifi(c)) return;
        ContentResolver cr = c.getContentResolver();
        try {
            if (Settings.Global.getInt(cr, KEY, 0) != 1) Settings.Global.putInt(cr, KEY, 1);
        } catch (SecurityException ignored) { }
    }

    /** Réveil de l'appli à chaque Wi-Fi retrouvé, même fermée (jusqu'au prochain redémarrage). */
    private static void watch(Context c, boolean on) {
        ConnectivityManager cm = c.getSystemService(ConnectivityManager.class);
        if (cm == null) return;
        int flags = PendingIntent.FLAG_UPDATE_CURRENT | (Build.VERSION.SDK_INT >= 31 ? PendingIntent.FLAG_MUTABLE : 0);
        PendingIntent pi = PendingIntent.getBroadcast(c, 1, new Intent(c, Wireless.class), flags);
        try {
            if (on) {
                NetworkRequest req = new NetworkRequest.Builder().addTransportType(NetworkCapabilities.TRANSPORT_WIFI).build();
                cm.registerNetworkCallback(req, pi);
            } else {
                cm.unregisterNetworkCallback(pi);
            }
        } catch (RuntimeException ignored) { }
    }

    private static boolean onWifi(Context c) {
        ConnectivityManager cm = c.getSystemService(ConnectivityManager.class);
        if (cm == null) return false;
        for (Network n : cm.getAllNetworks()) {
            NetworkCapabilities caps = cm.getNetworkCapabilities(n);
            if (caps != null && caps.hasTransport(NetworkCapabilities.TRANSPORT_WIFI)) return true;
        }
        return false;
    }

    private static SharedPreferences prefs(Context c) {
        return c.getSharedPreferences(StatusReceiver.PREFS, Context.MODE_PRIVATE);
    }
}
