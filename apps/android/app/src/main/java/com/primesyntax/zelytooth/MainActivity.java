package com.primesyntax.zelytooth;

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
import android.content.res.ColorStateList;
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
import android.widget.SeekBar;
import android.widget.TextView;

import org.json.JSONArray;
import org.json.JSONObject;

import java.io.File;
import java.io.FileOutputStream;
import java.lang.reflect.Method;
import java.nio.charset.StandardCharsets;
import java.util.ArrayList;
import java.util.HashSet;
import java.util.List;
import java.util.Set;

public final class MainActivity extends Activity implements SharedPreferences.OnSharedPreferenceChangeListener {
    private static final int BG = 0xFF0E0F13, CARD = 0xFF171A21, LINE = 0xFF232733,
            TEXT = 0xFFF2F4F8, MUTED = 0xFF8A91A0, ACCENT = 0xFF4F8CFF, OK = 0xFF35D07F, WARN = 0xFFFFB547, OFF = 0xFF3A3F4B;
    /** Couleurs proposées pour la barre lumineuse. */
    private static final String[] COLORS = { "#2F6BFF", "#00C8FF", "#2EE59D", "#FFD23F", "#FF8A00", "#FF3B47", "#FF4FD8", "#8A5CFF", "#FFFFFF" };

    private LinearLayout root;
    private SharedPreferences prefs;
    private final Set<String> open = new HashSet<>();
    private boolean dragging;
    private String shown;
    private int editSeq;
    private final Handler ui = new Handler(Looper.getMainLooper());
    private final Runnable tick = new Runnable() {
        @Override public void run() { render(false); ui.postDelayed(this, 2000); }
    };
    private final BroadcastReceiver btChanges = new BroadcastReceiver() {
        @Override public void onReceive(Context c, Intent i) { render(false); }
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
        // Dossier lu par le service du PC (réglages changés ici).
        getExternalFilesDir("edits");
        if (state == null) {
            // Démarrage à froid : animation du logo par-dessus l'appli, puis les demandes d'autorisation.
            android.widget.FrameLayout frame = new android.widget.FrameLayout(this);
            frame.addView(scroll);
            SplashView splash = new SplashView(this, () -> {
                frame.removeViewAt(1);
                askPermissions();
            });
            frame.addView(splash);
            setContentView(frame);
        } else {
            setContentView(scroll);
            askPermissions();
        }
    }

    private void askPermissions() {
        List<String> ask = new ArrayList<>();
        if (Build.VERSION.SDK_INT >= 31 && checkSelfPermission(Manifest.permission.BLUETOOTH_CONNECT) != PackageManager.PERMISSION_GRANTED)
            ask.add(Manifest.permission.BLUETOOTH_CONNECT);
        if (Build.VERSION.SDK_INT >= 33 && checkSelfPermission(Manifest.permission.POST_NOTIFICATIONS) != PackageManager.PERMISSION_GRANTED)
            ask.add(Manifest.permission.POST_NOTIFICATIONS);
        if (!ask.isEmpty()) requestPermissions(ask.toArray(new String[0]), 1);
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
        Wireless.ensure(this);
        shown = null;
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
    public void onRequestPermissionsResult(int code, String[] perms, int[] results) { render(true); }

    @Override
    public void onSharedPreferenceChanged(SharedPreferences sp, String key) { ui.post(() -> render(false)); }

    private boolean usbConnected() {
        Intent usb = registerReceiver(null, new IntentFilter("android.hardware.usb.action.USB_STATE"));
        return usb != null && usb.getBooleanExtra("connected", false);
    }

    /** USB : tant que le câble est là. Wi-Fi : le service donne des nouvelles toutes les 10 s. */
    private boolean pcConnected() {
        if (!prefs.getBoolean("pc", false)) return false;
        if (wifiLink()) return System.currentTimeMillis() - prefs.getLong("at", 0) < 30000;
        return usbConnected();
    }

    private boolean wifiLink() { return "wifi".equals(prefs.getString("link", "usb")); }

    private void render(boolean force) {
        if (dragging) return;
        boolean pc = pcConnected();
        boolean wifiOk = Wireless.allowed(this), wifiOn = wifiOk && Wireless.wanted(this);
        String list = prefs.getString("devices", "");
        String pads = pc ? prefs.getString("pads", "[]") : "[]";
        List<BluetoothDevice> paired = pairedDevices();
        StringBuilder sig = new StringBuilder().append(pc).append(wifiLink()).append(wifiOk).append(wifiOn).append('|').append(list).append('|').append(pads).append('|').append(open);
        if (paired == null) sig.append("|?");
        else for (BluetoothDevice d : paired) sig.append('|').append(d.getAddress()).append(isConnected(d));
        String s = sig.toString();
        if (!force && s.equals(shown)) return;
        shown = s;

        root.removeAllViews();
        TextView title = text("ZelyTooth", 30, TEXT, true);
        title.setPadding(0, dp(8), 0, dp(20));
        root.addView(title);

        LinearLayout status = card();
        status.setOrientation(LinearLayout.HORIZONTAL);
        status.setGravity(Gravity.CENTER_VERTICAL);
        status.addView(dot(pc ? OK : OFF, 12));
        LinearLayout col = new LinearLayout(this);
        col.setOrientation(LinearLayout.VERTICAL);
        col.setPadding(dp(14), 0, 0, 0);
        col.addView(text("PC", 17, TEXT, true));
        TextView state = text(pc ? (wifiLink() ? "Connecté · Wi-Fi" : "Connecté · USB") : "Non connecté", 14, pc ? OK : MUTED, false);
        state.setPadding(0, dp(4), 0, 0);
        col.addView(state);
        col.setLayoutParams(new LinearLayout.LayoutParams(0, -2, 1f));
        status.addView(col);
        // Sans fil : le PC retrouve le téléphone par le Wi-Fi quand le câble n'est pas branché.
        TextView wifi = text(wifiOk ? (wifiOn ? "Wi-Fi activé" : "Wi-Fi désactivé") : "Wi-Fi · brancher une fois", 13,
                wifiOn ? TEXT : MUTED, true);
        wifi.setPadding(dp(12), dp(8), dp(12), dp(8));
        GradientDrawable pill = round(wifiOn ? 0x334F8CFF : BG, 10);
        pill.setStroke(dp(1), wifiOn ? ACCENT : LINE);
        wifi.setBackground(pill);
        if (wifiOk) wifi.setOnClickListener(v -> { Wireless.set(this, !wifiOn); render(true); });
        status.addView(wifi);
        root.addView(status);

        // Manettes : batterie et réglages (gardés par le PC, modifiables ici).
        JSONArray padList;
        try { padList = new JSONArray(pads); } catch (Exception e) { padList = new JSONArray(); }
        if (padList.length() > 0) {
            root.addView(section("Manettes"));
            for (int i = 0; i < padList.length(); i++) {
                JSONObject p = padList.optJSONObject(i);
                if (p == null) continue;
                View c = padCard(p);
                LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(-1, -2);
                if (i > 0) lp.topMargin = dp(12);
                c.setLayoutParams(lp);
                root.addView(c);
            }
        }

        // Claviers et souris relayés.
        if (pc && list != null && !list.isEmpty()) {
            LinearLayout box = card();
            boolean first = true;
            for (String line : list.split("\n")) {
                int sep = line.indexOf(':');
                String kind = sep > 0 ? line.substring(0, sep) : "0";
                if (kind.equals("1")) continue;
                String name = sep > 0 ? line.substring(sep + 1) : line;
                if (!first) box.addView(divider());
                first = false;
                box.addView(row(name, kindLabel(kind), ACCENT));
            }
            if (!first) {
                root.addView(section("Claviers et souris"));
                root.addView(box);
            }
        }

        root.addView(section("Bluetooth"));
        LinearLayout bt = card();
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

        TextView btn = text("Paramètres Bluetooth", 16, TEXT, true);
        btn.setGravity(Gravity.CENTER);
        btn.setPadding(dp(16), dp(16), dp(16), dp(16));
        btn.setBackground(round(ACCENT, 14));
        LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(-1, -2);
        lp.topMargin = dp(24);
        btn.setLayoutParams(lp);
        btn.setOnClickListener(v -> startActivity(new Intent(Settings.ACTION_BLUETOOTH_SETTINGS)));
        root.addView(btn);
    }

    // ---- Manettes --------------------------------------------------------------------------------------------

    private View padCard(JSONObject p) {
        String key = p.optString("key");
        JSONObject s = p.optJSONObject("settings");
        if (s == null) s = new JSONObject();
        String model = s.optString("model", "");
        boolean expanded = open.contains(key);

        LinearLayout c = card();
        LinearLayout head = new LinearLayout(this);
        head.setOrientation(LinearLayout.HORIZONTAL);
        head.setGravity(Gravity.CENTER_VERTICAL);
        LinearLayout names = new LinearLayout(this);
        names.setOrientation(LinearLayout.VERTICAL);
        names.setLayoutParams(new LinearLayout.LayoutParams(0, -2, 1f));
        TextView n = text(model.isEmpty() ? p.optString("name") : model, 17, TEXT, true);
        n.setSingleLine(true);
        names.addView(n);
        TextView sub = text("ds4".equals(s.optString("emulation")) ? "Vue comme DualShock 4" : "Vue comme Xbox 360", 13, MUTED, false);
        sub.setPadding(0, dp(5), 0, 0);
        names.addView(sub);
        head.addView(names);

        int level = p.optInt("battery", -1), st = p.optInt("status", 0);
        if (level >= 0) {
            boolean charging = st == 2;
            boolean low = level <= Math.max(s.optInt("lowBattery", 20), 10) && !charging;
            head.addView(text((charging ? "⚡ " : "") + level + " %", 15, low ? WARN : charging ? OK : TEXT, true));
        }
        TextView chev = text(expanded ? "\u2303" : "\u2304", 16, MUTED, true);
        chev.setPadding(dp(14), 0, 0, 0);
        head.addView(chev);
        head.setOnClickListener(v -> {
            if (!open.remove(key)) open.add(key);
            render(true);
        });
        c.addView(head);
        if (!expanded) return c;

        final JSONObject cur = s;
        c.addView(label("Manette imitée"));
        c.addView(segmented(new String[] { "Xbox 360", "DualShock 4" }, "ds4".equals(s.optString("emulation")) ? 1 : 0,
                i -> edit(key, "emulation", i == 1 ? "ds4" : "xbox360")));

        c.addView(label("Vibrations"));
        c.addView(slider(100, s.optInt("rumble", 100), " %", v -> edit(key, "rumble", v)));

        c.addView(label("Zone morte · stick gauche"));
        c.addView(slider(30, s.optInt("deadzoneL", 5), " %", v -> edit(key, "deadzoneL", v)));
        c.addView(label("Zone morte · stick droit"));
        c.addView(slider(30, s.optInt("deadzoneR", 5), " %", v -> edit(key, "deadzoneR", v)));

        c.addView(label("Boutons A/B et X/Y"));
        c.addView(segmented(new String[] { "Normal", "Inversés" }, s.optBoolean("swap") ? 1 : 0, i -> edit(key, "swap", i == 1)));

        if (p.optBoolean("rgb")) {
            c.addView(label("Barre lumineuse"));
            c.addView(swatches(cur.optString("color", ""), col -> edit(key, "color", col)));
            c.addView(label("Luminosité"));
            c.addView(slider(100, s.optInt("brightness", 100), " %", v -> edit(key, "brightness", v)));
        }
        if (p.optBoolean("playerLed")) {
            c.addView(label("LED joueur"));
            c.addView(segmented(new String[] { "Auto", "1", "2", "3", "4" }, Math.max(0, Math.min(4, s.optInt("player", 0))),
                    i -> edit(key, "player", i)));
        }

        c.addView(label("Alerte batterie faible"));
        int[] th = { 0, 10, 20, 30 };
        int sel = 2;
        for (int i = 0; i < th.length; i++) if (th[i] == s.optInt("lowBattery", 20)) sel = i;
        c.addView(segmented(new String[] { "Non", "10 %", "20 %", "30 %" }, sel, i -> edit(key, "lowBattery", th[i])));
        return c;
    }

    /** Réglage changé ici : fichier lu par le service (→ PC, qui le garde) et affichage immédiat. */
    private void edit(String key, String field, Object value) {
        try {
            JSONObject o = new JSONObject().put("key", key).put("set", new JSONObject().put(field, value));
            File dir = getExternalFilesDir("edits");
            if (dir != null) {
                String name = String.format("e%015d%04d", System.currentTimeMillis(), editSeq++ % 10000);
                File tmp = new File(dir, name + ".tmp");
                try (FileOutputStream out = new FileOutputStream(tmp)) {
                    out.write(o.toString().getBytes(StandardCharsets.UTF_8));
                }
                //noinspection ResultOfMethodCallIgnored
                tmp.renameTo(new File(dir, name + ".json"));
            }
            JSONArray a = new JSONArray(prefs.getString("pads", "[]"));
            for (int i = 0; i < a.length(); i++) {
                JSONObject p = a.getJSONObject(i);
                if (!key.equals(p.optString("key"))) continue;
                JSONObject s = p.optJSONObject("settings");
                if (s == null) p.put("settings", s = new JSONObject());
                s.put(field, value);
            }
            prefs.edit().putString("pads", a.toString()).apply();
        } catch (Exception ignored) { }
    }

    private interface IntPick { void pick(int i); }
    private interface StrPick { void pick(String s); }

    private View segmented(String[] labels, int selected, IntPick pick) {
        LinearLayout bar = new LinearLayout(this);
        bar.setOrientation(LinearLayout.HORIZONTAL);
        bar.setPadding(dp(3), dp(3), dp(3), dp(3));
        GradientDrawable bg = round(BG, 12);
        bg.setStroke(dp(1), LINE);
        bar.setBackground(bg);
        for (int i = 0; i < labels.length; i++) {
            final int idx = i;
            boolean on = i == selected;
            TextView t = text(labels[i], 14, on ? TEXT : MUTED, true);
            t.setGravity(Gravity.CENTER);
            t.setPadding(0, dp(10), 0, dp(10));
            t.setLayoutParams(new LinearLayout.LayoutParams(0, -2, 1f));
            if (on) t.setBackground(round(ACCENT, 9));
            else t.setOnClickListener(v -> pick.pick(idx));
            bar.addView(t);
        }
        return bar;
    }

    private View slider(int max, int value, String unit, IntPick done) {
        LinearLayout r = new LinearLayout(this);
        r.setOrientation(LinearLayout.HORIZONTAL);
        r.setGravity(Gravity.CENTER_VERTICAL);
        SeekBar bar = new SeekBar(this);
        bar.setMax(max);
        bar.setProgress(Math.max(0, Math.min(max, value)));
        bar.setProgressTintList(ColorStateList.valueOf(ACCENT));
        bar.setThumbTintList(ColorStateList.valueOf(TEXT));
        bar.setProgressBackgroundTintList(ColorStateList.valueOf(LINE));
        bar.setLayoutParams(new LinearLayout.LayoutParams(0, -2, 1f));
        TextView v = text(bar.getProgress() + unit, 14, TEXT, true);
        v.setGravity(Gravity.END);
        v.setLayoutParams(new LinearLayout.LayoutParams(dp(56), -2));
        bar.setOnSeekBarChangeListener(new SeekBar.OnSeekBarChangeListener() {
            @Override public void onProgressChanged(SeekBar s, int p, boolean user) { v.setText(p + unit); }
            @Override public void onStartTrackingTouch(SeekBar s) { dragging = true; }
            @Override public void onStopTrackingTouch(SeekBar s) {
                dragging = false;
                done.pick(s.getProgress());
            }
        });
        r.addView(bar);
        r.addView(v);
        return r;
    }

    private View swatches(String current, StrPick pick) {
        LinearLayout r = new LinearLayout(this);
        r.setOrientation(LinearLayout.HORIZONTAL);
        for (String col : COLORS) {
            boolean on = col.equalsIgnoreCase(current);
            View sw = new View(this);
            GradientDrawable g = new GradientDrawable();
            g.setShape(GradientDrawable.OVAL);
            g.setColor(0xFF000000 | Integer.parseInt(col.substring(1), 16));
            g.setStroke(dp(on ? 3 : 1), on ? TEXT : LINE);
            sw.setBackground(g);
            LinearLayout.LayoutParams lp = new LinearLayout.LayoutParams(0, dp(30), 1f);
            lp.setMargins(dp(3), 0, dp(3), 0);
            sw.setLayoutParams(lp);
            sw.setOnClickListener(v -> pick.pick(col));
            r.addView(sw);
        }
        return r;
    }

    private TextView label(String s) {
        TextView t = text(s, 13, MUTED, false);
        t.setPadding(dp(2), dp(18), 0, dp(8));
        return t;
    }

    // ---- Divers ----------------------------------------------------------------------------------------------

    private static String kindLabel(String kind) {
        switch (kind) {
            case "1": return "Manette";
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

    private GradientDrawable round(int color, int radius) {
        GradientDrawable g = new GradientDrawable();
        g.setColor(color);
        g.setCornerRadius(dp(radius));
        return g;
    }

    private LinearLayout card() {
        LinearLayout l = new LinearLayout(this);
        l.setOrientation(LinearLayout.VERTICAL);
        l.setPadding(dp(18), dp(16), dp(18), dp(16));
        GradientDrawable g = round(CARD, 18);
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
