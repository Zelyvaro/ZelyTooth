package com.primesyntax.relais;

import android.Manifest;
import android.app.Activity;
import android.bluetooth.BluetoothAdapter;
import android.bluetooth.BluetoothDevice;
import android.bluetooth.BluetoothManager;
import android.content.BroadcastReceiver;
import android.content.Context;
import android.content.Intent;
import android.content.IntentFilter;
import android.content.SharedPreferences;
import android.content.pm.PackageManager;
import android.graphics.Typeface;
import android.graphics.drawable.GradientDrawable;
import android.os.Build;
import android.os.Bundle;
import android.os.Handler;
import android.os.Looper;
import android.provider.Settings;
import android.view.Gravity;
import android.view.View;
import android.view.WindowInsets;
import android.widget.LinearLayout;
import android.widget.ScrollView;
import android.widget.TextView;

import java.lang.reflect.Method;
import java.util.ArrayList;
import java.util.List;
import java.util.Set;

public final class MainActivity extends Activity implements SharedPreferences.OnSharedPreferenceChangeListener {
    private static final int BG = 0xFF0E0F13, CARD = 0xFF171A21, LINE = 0xFF232733,
            TEXT = 0xFFF2F4F8, MUTED = 0xFF8A91A0, ACCENT = 0xFF4F8CFF, OK = 0xFF35D07F, OFF = 0xFF3A3F4B;

    private LinearLayout root;
    private SharedPreferences prefs;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final Runnable tick = new Runnable() {
        @Override public void run() { render(); ui.postDelayed(this, 2000); }
    };
    private final BroadcastReceiver btChanges = new BroadcastReceiver() {
        @Override public void onReceive(Context c, Intent i) { render(); }
    };

    @Override
    protected void onCreate(Bundle state) {
        super.onCreate(state);
        prefs = getSharedPreferences(StatusReceiver.PREFS, MODE_PRIVATE);
        ScrollView scroll = new ScrollView(this);
        scroll.setBackgroundColor(BG);
        scroll.setFillViewport(true);
        root = new LinearLayout(this);
        root.setOrientation(LinearLayout.VERTICAL);
        int p = dp(20);
        root.setPadding(p, p, p, p);
        scroll.addView(root);
        scroll.setOnApplyWindowInsetsListener((v, insets) -> {
            int top = Build.VERSION.SDK_INT >= 30 ? insets.getInsets(WindowInsets.Type.systemBars()).top : insets.getSystemWindowInsetTop();
            int bottom = Build.VERSION.SDK_INT >= 30 ? insets.getInsets(WindowInsets.Type.systemBars()).bottom : insets.getSystemWindowInsetBottom();
            root.setPadding(p, p + top, p, p + bottom);
            return insets;
        });
        setContentView(scroll);

        if (Build.VERSION.SDK_INT >= 31 && checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) != PackageManager.PERMISSION_GRANTED) {
            requestPermissions(new String[] { Manifest.permission.BLUETOOTH_CONNECT }, 1);
        }
    }

    @Override
    protected void onResume() {
        super.onResume();
        prefs.registerOnSharedPreferenceChangeListener(this);
        IntentFilter f = new IntentFilter();
        f.addAction(BluetoothDevice.ACTION_ACL_CONNECTED);
        f.addAction(BluetoothDevice.ACTION_ACL_DISCONNECTED);
        f.addAction(BluetoothDevice.ACTION_BOND_STATE_CHANGED);
        f.addAction(BluetoothAdapter.ACTION_STATE_CHANGED);
        f.addAction("android.hardware.usb.action.USB_STATE");
        if (Build.VERSION.SDK_INT >= 33) registerReceiver(btChanges, f, RECEIVER_EXPORTED);
        else registerReceiver(btChanges, f);
        ui.post(tick);
    }

    @Override
    protected void onPause() {
        super.onPause();
        prefs.unregisterOnSharedPreferenceChangeListener(this);
        try { unregisterReceiver(btChanges); } catch (Exception ignored) { }
        ui.removeCallbacks(tick);
    }

    @Override
    public void onRequestPermissionsResult(int code, String[] perms, int[] results) { render(); }

    @Override
    public void onSharedPreferenceChanged(SharedPreferences sp, String key) { ui.post(this::render); }

    private boolean usbConnected() {
        Intent usb = registerReceiver(null, new IntentFilter("android.hardware.usb.action.USB_STATE"));
        return usb != null && usb.getBooleanExtra("connected", false);
    }

    private void render() {
        root.removeAllViews();

        TextView title = text("Relais", 30, TEXT, true);
        title.setPadding(0, dp(8), 0, dp(20));
        root.addView(title);

        boolean pc = prefs.getBoolean("pc", false) && usbConnected();
        LinearLayout status = card();
        status.setOrientation(LinearLayout.HORIZONTAL);
        status.setGravity(Gravity.CENTER_VERTICAL);
        status.addView(dot(pc ? OK : OFF, 12));
        LinearLayout col = new LinearLayout(this);
        col.setOrientation(LinearLayout.VERTICAL);
        col.setPadding(dp(14), 0, 0, 0);
        col.addView(text("PC", 17, TEXT, true));
        col.addView(text(pc ? "Connecté" : "Non connecté", 14, pc ? OK : MUTED, false));
        status.addView(col);
        root.addView(status);

        // Appareils relayés vers le PC.
        String list = prefs.getString("devices", "");
        if (pc && list != null && !list.isEmpty()) {
            root.addView(section("Relayés vers le PC"));
            LinearLayout box = card();
            boolean first = true;
            for (String line : list.split("\n")) {
                int sep = line.indexOf(':');
                String kind = sep > 0 ? line.substring(0, sep) : "0";
                String name = sep > 0 ? line.substring(sep + 1) : line;
                if (!first) box.addView(divider());
                first = false;
                box.addView(row(name, kindLabel(kind), ACCENT));
            }
            root.addView(box);
        }

        // Appareils Bluetooth appairés.
        root.addView(section("Bluetooth"));
        LinearLayout bt = card();
        List<BluetoothDevice> paired = pairedDevices();
        if (paired == null) {
            bt.addView(text("Autorisation Bluetooth requise", 15, MUTED, false));
            bt.setOnClickListener(v -> {
                if (Build.VERSION.SDK_INT >= 31) requestPermissions(new String[] { Manifest.permission.BLUETOOTH_CONNECT }, 1);
            });
        } else if (paired.isEmpty()) {
            bt.addView(text("Aucun appareil", 15, MUTED, false));
        } else {
            boolean first = true;
            for (BluetoothDevice d : paired) {
                if (!first) bt.addView(divider());
                first = false;
                boolean on = isConnected(d);
                String name;
                try { name = d.getName(); } catch (SecurityException e) { name = null; }
                bt.addView(row(name == null ? d.getAddress() : name, on ? "Connecté" : "Hors ligne", on ? OK : OFF));
            }
        }
        root.addView(bt);

        TextView open = text("Paramètres Bluetooth", 16, TEXT, true);
        open.setGravity(Gravity.CENTER);
        open.setPadding(dp(16), dp(16), dp(16), dp(16));
        GradientDrawable g = new GradientDrawable();
        g.setColor(ACCENT);
        g.setCornerRadius(dp(14));
        open.setBackground(g);
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(-1, -2);
        lp.topMargin = dp(24);
        open.setLayoutParams(lp);
        open.setOnClickListener(v -> startActivity(new Intent(Settings.ACTION_BLUETOOTH_SETTINGS)));
        root.addView(open);
    }

    private static String kindLabel(String kind) {
        switch (kind) {
            case "1": return "Manette Xbox";
            case "2": return "Touches";
            case "3": return "Souris";
            default: return "Appareil";
        }
    }

    private List<BluetoothDevice> pairedDevices() {
        if (Build.VERSION.SDK_INT >= 31 && checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) != PackageManager.PERMISSION_GRANTED) return null;
        BluetoothManager m = getSystemService(BluetoothManager.class);
        BluetoothAdapter a = m == null ? null : m.getAdapter();
        List<BluetoothDevice> out = new ArrayList<>();
        if (a == null || !a.isEnabled()) return out;
        try {
            Set<BluetoothDevice> set = a.getBondedDevices();
            if (set != null) out.addAll(set);
        } catch (SecurityException e) {
            return null;
        }
        out.sort((x, y) -> Boolean.compare(isConnected(y), isConnected(x)));
        return out;
    }

    private static boolean isConnected(BluetoothDevice d) {
        try {
            Method m = BluetoothDevice.class.getMethod("isConnected");
            return (Boolean) m.invoke(d);
        } catch (Throwable t) {
            return false;
        }
    }

    private LinearLayout card() {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.VERTICAL);
        l.setPadding(dp(18), dp(16), dp(18), dp(16));
        GradientDrawable g = new GradientDrawable();
        g.setColor(CARD);
        g.setCornerRadius(dp(18));
        g.setStroke(dp(1), LINE);
        l.setBackground(g);
        return l;
    }

    private View row(String name, String state, int color) {
        LinearLayout r = new LinearLayout(this);
        r.setOrientation(LinearLayout.HORIZONTAL);
        r.setGravity(Gravity.CENTER_VERTICAL);
        r.setPadding(0, dp(8), 0, dp(8));
        TextView n = text(name, 16, TEXT, false);
        n.setLayoutParams(new LinearLayout.LayoutParams(0, -2, 1f));
        n.setSingleLine(true);
        r.addView(n);
        TextView s = text(state, 13, color == OFF ? MUTED : color, false);
        s.setPadding(dp(12), 0, dp(10), 0);
        r.addView(s);
        r.addView(dot(color, 8));
        return r;
    }

    private TextView section(String label) {
        TextView t = text(label.toUpperCase(), 12, MUTED, true);
        t.setLetterSpacing(0.08f);
        t.setPadding(dp(4), dp(26), 0, dp(10));
        return t;
    }

    private View divider() {
        View v = new View(this);
        v.setBackgroundColor(LINE);
        v.setLayoutParams(new LinearLayout.LayoutParams(-1, dp(1)));
        return v;
    }

    private View dot(int color, int size) {
        View v = new View(this);
        GradientDrawable g = new GradientDrawable();
        g.setShape(GradientDrawable.OVAL);
        g.setColor(color);
        v.setBackground(g);
        v.setLayoutParams(new LinearLayout.LayoutParams(dp(size), dp(size)));
        return v;
    }

    private TextView text(String s, int sp, int color, boolean bold) {
        TextView t = new TextView(this);
        t.setText(s);
        t.setTextSize(sp);
        t.setTextColor(color);
        t.setTypeface(Typeface.create("sans-serif", bold ? Typeface.BOLD : Typeface.NORMAL));
        t.setIncludeFontPadding(false);
        return t;
    }

    private int dp(int v) { return Math.round(v * getResources().getDisplayMetrics().density); }
}
