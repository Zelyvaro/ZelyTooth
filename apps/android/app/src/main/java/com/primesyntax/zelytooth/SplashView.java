package com.primesyntax.zelytooth;

import android.content.Context;
import android.graphics.Bitmap;
import android.graphics.BitmapFactory;
import android.graphics.Canvas;
import android.graphics.Color;
import android.graphics.LinearGradient;
import android.graphics.Paint;
import android.graphics.Path;
import android.graphics.PorterDuff;
import android.graphics.PorterDuffXfermode;
import android.graphics.RadialGradient;
import android.graphics.RectF;
import android.graphics.RecordingCanvas;
import android.graphics.RenderEffect;
import android.graphics.RenderNode;
import android.graphics.Shader;
import android.graphics.Typeface;
import android.os.Build;
import android.os.SystemClock;
import android.view.MotionEvent;
import android.view.View;

/**
 * Animation de démarrage : le Z se trace avec une étincelle, le T le rejoint et rebondit, le logo s'illumine,
 * des ondes et des particules partent, un reflet le balaie, puis le nom apparaît lettre par lettre.
 * Mêmes coordonnées et mêmes temps que Logo.cs (Windows). Un toucher la passe.
 */
final class SplashView extends View {
    interface Done { void done(); }

    private static final float SLANT = 0.16f, STROKE = 8.5f;
    private static final float[][] Z = { { 16, 32 }, { 46, 32 }, { 16, 68 }, { 46, 68 } };
    private static final float[][] BAR = { { 46, 32 }, { 84, 32 } };
    private static final float[][] STEM = { { 67, 32 }, { 67, 68 } };
    private static final int BG = 0xFF0E0F13, BLUE = 0xFF4F8CFF, CYAN = 0xFF00D6FF;
    private static final float HOLD = 2.15f, FADE_OUT = 0.3f;
    private static final int PARTICLES = 28;
    private static final String NAME = "ZelyTooth";

    private final Done done;
    /** Heure de la première image : l'animation part de là, pas du lancement (démarrage à froid lent). */
    private long start = -1;
    private float skip;
    private boolean finished;

    private final Paint zPaint = stroke(), tPaint = stroke(), glowPaint = stroke(), ring = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Paint fill = new Paint(Paint.ANTI_ALIAS_FLAG), text = new Paint(Paint.ANTI_ALIAS_FLAG), shine = new Paint(Paint.ANTI_ALIAS_FLAG);
    private final Path zPath = new Path(), barPath = new Path(), stemPath = new Path();
    private final float[] tip = new float[2];
    private RenderNode glowNode;
    /** Le vrai logo, qui remplace le tracé pendant l'illumination. */
    private final Bitmap real;
    private final Paint realPaint = new Paint(Paint.ANTI_ALIAS_FLAG | Paint.FILTER_BITMAP_FLAG);
    private final RectF realBox = new RectF();

    // Repère de la frame courante.
    private float cx, cy, k;

    SplashView(Context c, Done done) {
        super(c);
        this.done = done;
        real = BitmapFactory.decodeResource(c.getResources(), R.drawable.logo_zt);
        tPaint.setColor(Color.WHITE);
        ring.setStyle(Paint.Style.STROKE);
        text.setColor(0xFFF2F4F8);
        text.setTypeface(Typeface.create("sans-serif-medium", Typeface.NORMAL));
        shine.setXfermode(new PorterDuffXfermode(PorterDuff.Mode.SRC_ATOP));
        if (Build.VERSION.SDK_INT >= 31) {
            glowNode = new RenderNode("glow");
        }
    }

    private static Paint stroke() {
        Paint p = new Paint(Paint.ANTI_ALIAS_FLAG);
        p.setStyle(Paint.Style.STROKE);
        p.setStrokeCap(Paint.Cap.ROUND);
        p.setStrokeJoin(Paint.Join.ROUND);
        return p;
    }

    @Override
    public boolean onTouchEvent(MotionEvent e) {
        if (e.getAction() == MotionEvent.ACTION_UP) {
            float t = now();
            if (t < HOLD) skip += HOLD - t;
        }
        return true;
    }

    private float now() {
        if (start < 0) start = SystemClock.uptimeMillis();
        return (SystemClock.uptimeMillis() - start) / 1000f + skip;
    }

    // ---- Chorégraphie (identique à LogoSpec dans Logo.cs) ----------------------------------------------------

    private static float clamp01(float v) { return v < 0 ? 0 : v > 1 ? 1 : v; }
    private static float outCubic(float u) { float a = 1 - u; return 1 - a * a * a; }
    private static float inOutCubic(float u) { return u < 0.5f ? 4 * u * u * u : 1 - (float) Math.pow(-2 * u + 2, 3) / 2; }
    private static float outBack(float u) { float c = 1.9f, a = u - 1; return 1 + (c + 1) * a * a * a + c * a * a; }
    private static float zAt(float t) { return inOutCubic(clamp01((t - 0.10f) / 0.60f)); }
    private static float barAt(float t) { return outCubic(clamp01((t - 0.58f) / 0.27f)); }
    private static float stemAt(float t) { float u = clamp01((t - 0.76f) / 0.30f); return u <= 0 ? 0 : outBack(u); }
    private static float pulseAt(float t) { float u = (t - 1.02f) / 0.40f; return u > 0 && u < 1 ? (float) Math.sin(Math.PI * u) : 0; }
    private static float realAt(float t) { return clamp01((t - 1.02f) / 0.18f); }
    private static float lineAt(float t) { return 1 - clamp01((t - 1.20f) / 0.10f); }
    private static float rippleAt(int i, float t) { float u = (t - (1.02f + 0.16f * i)) / 0.95f; return u > 0 && u < 1 ? u : -1; }
    private static float shineAt(float t) { float u = (t - 1.12f) / 0.50f; return u > 0 && u < 1 ? u : -1; }
    private static float letterAt(int j, float t) { return outCubic(clamp01((t - (1.15f + 0.04f * j)) / 0.40f)); }
    private static double rnd(int i) { double v = Math.sin(i * 12.9898 + 78.233) * 43758.5453; return v - Math.floor(v); }

    /** Particule i : {x, y, taille, opacité} en unités de la grille (centre 0,0), ou null. */
    private static float[] particle(int i, float t) {
        double a = i * 2 * Math.PI / PARTICLES + rnd(i) * 0.6;
        float ca = (float) Math.cos(a), sa = (float) Math.sin(a);
        float u = clamp01((t - 0.03f * (i % 6)) / 0.6f);
        if (u > 0 && u < 1) {
            float r = (float) (95 + 45 * rnd(i + 50)) * (1 - u * u * u);
            return new float[] { ca * r, sa * r, (float) (1.1 + 1.2 * rnd(i + 9)), (float) Math.sin(Math.PI * u) * 0.9f };
        }
        u = (float) ((t - 1.02 - 0.05 * rnd(i + 3)) / 0.75);
        if (u > 0 && u < 1) {
            float r = 28 + (float) (55 + 40 * rnd(i + 77)) * outCubic(u);
            return new float[] { ca * r, sa * r, (float) ((1.6 + 1.4 * rnd(i + 21)) * (1 - 0.6 * u)), (1 - u) * 0.95f };
        }
        return null;
    }

    private float px(float x, float y) { return cx + (x - SLANT * (y - 50) - 50) * k; }
    private float py(float y) { return cy + (y - 50) * k; }

    /** Début de la ligne brisée (fraction f de sa longueur, prolongée au-delà de 1) ; tip = extrémité. */
    private boolean partial(float[][] pts, float f, Path out) {
        out.reset();
        tip[0] = px(pts[0][0], pts[0][1]);
        tip[1] = py(pts[0][1]);
        if (f <= 0.0005f) return false;
        float total = 0;
        for (int i = 1; i < pts.length; i++) total += (float) Math.hypot(pts[i][0] - pts[i - 1][0], pts[i][1] - pts[i - 1][1]);
        float left = total * f;
        out.moveTo(tip[0], tip[1]);
        for (int i = 1; i < pts.length; i++) {
            float dx = pts[i][0] - pts[i - 1][0], dy = pts[i][1] - pts[i - 1][1];
            float len = (float) Math.hypot(dx, dy);
            if (left <= len || i == pts.length - 1) {
                float ex = pts[i - 1][0] + dx * left / len, ey = pts[i - 1][1] + dy * left / len;
                tip[0] = px(ex, ey);
                tip[1] = py(ey);
                out.lineTo(tip[0], tip[1]);
                break;
            }
            out.lineTo(px(pts[i][0], pts[i][1]), py(pts[i][1]));
            left -= len;
        }
        return true;
    }

    @Override
    protected void onDraw(Canvas canvas) {
        float t = now();
        int w = getWidth(), h = getHeight();
        float logo = Math.min(w, h) * 0.40f;
        float pulse = pulseAt(t);
        cx = w / 2f;
        cy = h * 0.44f;
        k = logo / 100f * (1 + 0.045f * pulse);
        float unit = logo / 100f;

        canvas.drawColor(BG);
        // Halo de fond.
        float haloA = outCubic(clamp01(t / 0.6f)) * (0.55f + 0.45f * pulse);
        fill.setShader(new RadialGradient(cx, cy, logo * 1.25f, Color.argb((int) (80 * haloA), 0x4F, 0x8C, 0xFF), 0x004F8CFF, Shader.TileMode.CLAMP));
        canvas.drawCircle(cx, cy, logo * 1.25f, fill);
        fill.setShader(null);

        float z = zAt(t), bar = barAt(t), stem = stemAt(t);
        boolean hasZ = partial(Z, z, zPath);
        float zx = tip[0], zy = tip[1];
        boolean hasBar = partial(BAR, bar, barPath);
        float bx = tip[0], by = tip[1];
        boolean hasStem = partial(STEM, stem, stemPath);
        float sx = tip[0], sy = tip[1];
        float sw = STROKE * k;

        // Halo des traits : flou matériel (Android 12+), sinon trait large translucide.
        glowPaint.setStrokeWidth(sw * 1.7f);
        glowPaint.setColor(Color.argb((int) (150 + 105 * pulse), 0x3F, 0x9C, 0xFF));
        if (glowNode != null && canvas.isHardwareAccelerated()) {
            glowNode.setPosition(0, 0, w, h);
            float r = logo * 0.11f;
            glowNode.setRenderEffect(RenderEffect.createBlurEffect(r, r, Shader.TileMode.DECAL));
            glowNode.setAlpha(0.55f + 0.45f * pulse);
            RecordingCanvas g = glowNode.beginRecording();
            if (hasZ) g.drawPath(zPath, glowPaint);
            if (hasBar) g.drawPath(barPath, glowPaint);
            if (hasStem) g.drawPath(stemPath, glowPaint);
            spark(g, z, zx, zy, sw * 2.6f);
            spark(g, bar, bx, by, sw * 2.6f);
            spark(g, stem, sx, sy, sw * 2.6f);
            glowNode.endRecording();
            canvas.drawRenderNode(glowNode);
        } else {
            glowPaint.setAlpha((int) (70 + 60 * pulse));
            glowPaint.setStrokeWidth(sw * 2.2f);
            if (hasZ) canvas.drawPath(zPath, glowPaint);
            if (hasBar) canvas.drawPath(barPath, glowPaint);
            if (hasStem) canvas.drawPath(stemPath, glowPaint);
        }

        // Ondes.
        for (int i = 0; i < 3; i++) {
            float u = rippleAt(i, t);
            if (u < 0) continue;
            float r = logo * (0.42f + 0.5f * outCubic(u));
            ring.setStrokeWidth((1.5f + 1.5f * (1 - u)) * getResources().getDisplayMetrics().density);
            ring.setColor(Color.argb((int) (120 * (1 - u)), 0x4F, 0x8C, 0xFF));
            canvas.drawCircle(cx, cy, r, ring);
        }

        // Particules.
        for (int i = 0; i < PARTICLES; i++) {
            float[] p = particle(i, t);
            if (p == null) continue;
            int rgb = i % 3 == 0 ? 0xFFFFFF : 0x7FD8FF;
            float r = p[2] * unit * 1.6f;
            fill.setShader(new RadialGradient(cx + p[0] * unit, cy + p[1] * unit, r,
                    ((int) (255 * p[3]) << 24) | rgb, rgb, Shader.TileMode.CLAMP));
            canvas.drawCircle(cx + p[0] * unit, cy + p[1] * unit, r, fill);
        }
        fill.setShader(null);

        // Traits du logo (dans un calque si le reflet passe dessus).
        float s = shineAt(t);
        int layer = s >= 0 ? canvas.saveLayer(cx - logo, cy - logo, cx + logo, cy + logo, null) : -1;
        zPaint.setStrokeWidth(sw);
        zPaint.setShader(new LinearGradient(px(16, 32), py(32), px(46, 68), py(68), BLUE, CYAN, Shader.TileMode.CLAMP));
        tPaint.setStrokeWidth(sw);
        float realA = realAt(t);
        int line = (int) (255 * lineAt(t));
        zPaint.setAlpha(line);
        tPaint.setAlpha(line);
        if (hasZ && line > 0) canvas.drawPath(zPath, zPaint);
        if (hasBar && line > 0) canvas.drawPath(barPath, tPaint);
        if (hasStem && line > 0) canvas.drawPath(stemPath, tPaint);
        if (realA > 0) {
            float half = 98.2f * k / 2;
            realBox.set(cx - half, cy - half, cx + half, cy + half);
            realPaint.setAlpha((int) (255 * realA));
            canvas.drawBitmap(real, null, realBox, realPaint);
        }
        if (layer >= 0) {
            float span = logo * 1.6f, x = cx - span / 2 + span * s;
            shine.setShader(new LinearGradient(x - logo * 0.22f, cy - logo * 0.2f, x + logo * 0.22f, cy + logo * 0.2f,
                    new int[] { 0x00FFFFFF, 0xC8FFFFFF, 0x00FFFFFF }, null, Shader.TileMode.CLAMP));
            canvas.drawRect(cx - logo, cy - logo, cx + logo, cy + logo, shine);
            canvas.restoreToCount(layer);
        }
        spark(canvas, z, zx, zy, sw * 1.25f);
        spark(canvas, bar, bx, by, sw * 1.25f);
        spark(canvas, stem, sx, sy, sw * 1.25f);

        // Nom, lettre par lettre.
        text.setTextSize(logo * 0.2f);
        float total = text.measureText(NAME), x = cx - total / 2, base = cy + logo * 0.95f;
        float rise = logo * 0.09f;
        for (int j = 0; j < NAME.length(); j++) {
            String ch = NAME.substring(j, j + 1);
            float u = letterAt(j, t);
            if (u > 0) {
                text.setAlpha((int) (255 * u));
                canvas.drawText(ch, x, base + (1 - u) * rise, text);
            }
            x += text.measureText(ch);
        }

        // Sortie : fondu qui révèle l'appli.
        float leave = clamp01((t - HOLD) / FADE_OUT);
        setAlpha(1 - leave * leave);
        setScaleX(1 + 0.04f * leave);
        setScaleY(1 + 0.04f * leave);
        if (leave >= 1) {
            if (!finished) {
                finished = true;
                post(done::done);
            }
            return;
        }
        postInvalidateOnAnimation();
    }

    private final Paint sparkPaint = new Paint(Paint.ANTI_ALIAS_FLAG);

    /** Étincelle au bout du trait pendant qu'il se dessine. */
    private void spark(Canvas c, float progress, float x, float y, float r) {
        if (progress <= 0 || progress >= 0.999f) return;
        float a = Math.min(1, Math.min(progress, 1 - progress) * 8);
        sparkPaint.setShader(new RadialGradient(x, y, r,
                new int[] { Color.argb((int) (255 * a), 255, 255, 255), Color.argb((int) (170 * a), 0x7F, 0xE8, 0xFF), 0x004F8CFF },
                new float[] { 0, 0.35f, 1 }, Shader.TileMode.CLAMP));
        c.drawCircle(x, y, r, sparkPaint);
    }
}
