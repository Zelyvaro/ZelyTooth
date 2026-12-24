package com.primesyntax.zelytooth;

import android.app.Notification;
import android.app.NotificationChannel;
import android.app.NotificationManager;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.SharedPreferences;
import android.os.Build;

import org.json.JSONArray;
import org.json.JSONObject;

/** État transmis par le service du PC : PC connecté, appareils relayés, manettes (batterie, réglages). */
public final class StatusReceiver extends BroadcastReceiver {
    static final String PREFS = "status";
    private static final String CHANNEL = "batterie";

    @Override
    public void onReceive(Context context, Intent intent) {
        String devices = intent.getStringExtra("devices");
        String pads = intent.getStringExtra("pads");
        boolean pc = intent.getBooleanExtra("pc", false);
        SharedPreferences prefs = context.getSharedPreferences(PREFS, Context.MODE_PRIVATE);
        prefs.edit()
                .putBoolean("pc", pc)
                .putString("devices", devices == null ? "" : devices)
                .putString("pads", pc && pads != null ? pads : "[]")
                .putString("link", "wifi".equals(intent.getStringExtra("link")) ? "wifi" : "usb")
                .putLong("at", intent.getLongExtra("at", System.currentTimeMillis()))
                .apply();
        if (pc && pads != null) lowBattery(context, prefs, pads);
        // Le PC vient peut-être d'accorder le droit de rallumer le débogage sans fil.
        if (pc) Wireless.ensure(context);
    }

    /** Une notification par passage sous le seuil choisi (réarmée en charge ou 5 points au-dessus). */
    private static void lowBattery(Context c, SharedPreferences prefs, String pads) {
        try {
            JSONArray a = new JSONArray(pads);
            SharedPreferences.Editor ed = prefs.edit();
            for (int i = 0; i < a.length(); i++) {
                JSONObject p = a.getJSONObject(i);
                int level = p.optInt("battery", -1), status = p.optInt("status", 0);
                JSONObject s = p.optJSONObject("settings");
                int threshold = s == null ? 20 : s.optInt("lowBattery", 20);
                String key = "warned:" + p.optString("key");
                boolean charging = status == 2 || status == 5;
                if (level < 0 || threshold <= 0) continue;
                if (charging || level > threshold + 5) { ed.remove(key); continue; }
                if (level > threshold || prefs.getBoolean(key, false)) continue;
                ed.putBoolean(key, true);
                String name = s != null && s.optString("model").length() > 0 ? s.optString("model") : p.optString("name");
                notify(c, p.optString("key").hashCode(), name, level);
            }
            ed.apply();
        } catch (Exception ignored) { }
    }

    private static void notify(Context c, int id, String name, int level) {
        NotificationManager nm = c.getSystemService(NotificationManager.class);
        if (nm == null) return;
        Notification.Builder b;
        if (Build.VERSION.SDK_INT >= 26) {
            nm.createNotificationChannel(new NotificationChannel(CHANNEL, "Batterie des manettes", NotificationManager.IMPORTANCE_DEFAULT));
            b = new Notification.Builder(c, CHANNEL);
        } else {
            b = new Notification.Builder(c);
        }
        b.setSmallIcon(R.drawable.ic_zelytooth_mono)
                .setContentTitle(name)
                .setContentText("Batterie faible · " + level + " %")
                .setAutoCancel(true);
        try { nm.notify(id, b.build()); } catch (SecurityException ignored) { }
    }
}
