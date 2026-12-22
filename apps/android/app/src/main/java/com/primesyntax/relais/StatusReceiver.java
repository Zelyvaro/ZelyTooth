package com.primesyntax.relais;

import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;

/** État transmis par le service du PC : PC connecté + appareils relayés. */
public final class StatusReceiver extends BroadcastReceiver {
    static final String PREFS = "status";

    @Override
    public void onReceive(Context context, Intent intent) {
        String devices = intent.getStringExtra("devices");
        context.getSharedPreferences(PREFS, Context.MODE_PRIVATE).edit()
                .putBoolean("pc", intent.getBooleanExtra("pc", false))
                .putString("devices", devices == null ? "" : devices)
                .putLong("at", intent.getLongExtra("at", System.currentTimeMillis()))
                .apply();
    }
}
