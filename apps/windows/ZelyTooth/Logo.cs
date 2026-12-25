using System;
using System.Windows;
using System.Windows.Media;

namespace ZelyTooth;

/// <summary>
/// Logo ZT et chorégraphie de l'animation de démarrage (en secondes). Mêmes coordonnées et mêmes temps que
/// SplashView.java (téléphone) : grille 100 × 100, Z et T partagent la barre du haut.
/// </summary>
static class LogoSpec
{
    public const double Slant = 0.16, Stroke = 8.5;
    public static readonly Point[] Z = { new(16, 32), new(46, 32), new(16, 68), new(46, 68) };
    public static readonly Point[] Bar = { new(46, 32), new(84, 32) };
    public static readonly Point[] Stem = { new(67, 32), new(67, 68) };

    public static readonly Color Blue = Color.FromRgb(0x4F, 0x8C, 0xFF), Cyan = Color.FromRgb(0x00, 0xD6, 0xFF);

    /// <summary>Fin de l'animation, puis fondu de sortie.</summary>
    public const double Hold = 2.15, FadeOut = 0.3;

    public static double Clamp01(double v) => v < 0 ? 0 : v > 1 ? 1 : v;
    public static double OutCubic(double u) => 1 - Math.Pow(1 - u, 3);
    public static double InOutCubic(double u) => u < 0.5 ? 4 * u * u * u : 1 - Math.Pow(-2 * u + 2, 3) / 2;
    public static double OutBack(double u) { const double c = 1.9; return 1 + (c + 1) * Math.Pow(u - 1, 3) + c * Math.Pow(u - 1, 2); }

    /// <summary>Tracé du Z (0..1).</summary>
    public static double ZAt(double t) => InOutCubic(Clamp01((t - 0.10) / 0.60));
    /// <summary>Barre du T, qui part de la jonction vers la droite.</summary>
    public static double BarAt(double t) => OutCubic(Clamp01((t - 0.58) / 0.27));
    /// <summary>Jambe du T : tombe et rebondit (dépasse 1 un instant).</summary>
    public static double StemAt(double t) { double u = Clamp01((t - 0.76) / 0.30); return u <= 0 ? 0 : OutBack(u); }
    /// <summary>Impulsion lumineuse quand le logo est complet.</summary>
    public static double PulseAt(double t) { double u = (t - 1.02) / 0.40; return u is > 0 and < 1 ? Math.Sin(Math.PI * u) : 0; }
    /// <summary>Le tracé laisse place au vrai logo (assets/logo-zt.png), pendant l'illumination.</summary>
    public static double RealAt(double t) => Clamp01((t - 1.02) / 0.18);
    /// <summary>Le tracé ne s'efface qu'une fois recouvert.</summary>
    public static double LineAt(double t) => 1 - Clamp01((t - 1.20) / 0.10);
    /// <summary>Côté de l'image du logo, en unités de la grille : elle recouvre exactement le tracé.</summary>
    public const double RealSize = 98.2;
    /// <summary>Ondes (i = 0, 1, 2) : 0..1, ou -1 hors de leur temps.</summary>
    public static double RippleAt(int i, double t) { double u = (t - (1.02 + 0.16 * i)) / 0.95; return u is > 0 and < 1 ? u : -1; }
    /// <summary>Reflet qui balaie le logo : 0..1, ou -1.</summary>
    public static double ShineAt(double t) { double u = (t - 1.12) / 0.50; return u is > 0 and < 1 ? u : -1; }
    /// <summary>Lettre j du nom.</summary>
    public static double LetterAt(int j, double t) => OutCubic(Clamp01((t - (1.15 + 0.04 * j)) / 0.40));

    public static Point Skew(Point p) => new(p.X - Slant * (p.Y - 50), p.Y);

    /// <summary>Pseudo-hasard fixe (identique sur PC et téléphone).</summary>
    public static double Rnd(int i) { double v = Math.Sin(i * 12.9898 + 78.233) * 43758.5453; return v - Math.Floor(v); }

    public const int Particles = 28;

    /// <summary>
    /// Particule i à l'instant t : position (en unités de la grille, centre = 0,0), taille et opacité.
    /// Au début elles convergent vers le logo, à l'illumination elles jaillissent.
    /// </summary>
    public static bool Particle(int i, double t, out double x, out double y, out double size, out double alpha)
    {
        double a = i * 2 * Math.PI / Particles + Rnd(i) * 0.6;
        double ca = Math.Cos(a), sa = Math.Sin(a);
        double u = Clamp01((t - 0.03 * (i % 6)) / 0.6);
        if (u > 0 && u < 1)
        {
            double r = (95 + 45 * Rnd(i + 50)) * (1 - u * u * u);
            x = ca * r; y = sa * r;
            size = 1.1 + 1.2 * Rnd(i + 9);
            alpha = Math.Sin(Math.PI * u) * 0.9;
            return true;
        }
        u = (t - 1.02 - 0.05 * Rnd(i + 3)) / 0.75;
        if (u > 0 && u < 1)
        {
            double r = 28 + (55 + 40 * Rnd(i + 77)) * OutCubic(u);
            x = ca * r; y = sa * r;
            size = (1.6 + 1.4 * Rnd(i + 21)) * (1 - 0.6 * u);
            alpha = (1 - u) * 0.95;
            return true;
        }
        x = y = size = alpha = 0;
        return false;
    }
}

/// <summary>Dessine le logo à l'instant <see cref="Time"/> (une valeur au-delà de 3 s donne le logo fixe).</summary>
sealed class LogoView : FrameworkElement
{
    public enum Kind { Crisp, Glow }

    double _time = 10;
    public double Time { get => _time; set { _time = value; InvalidateVisual(); } }
    public Kind Layer { get; init; } = Kind.Crisp;
    /// <summary>Taille en pixels de la grille 100 × 100.</summary>
    public double LogoSize { get; init; } = 100;

    static readonly ImageSource Real = Frozen(new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/logo-zt.png")));
    static readonly Brush White = Frozen(new SolidColorBrush(Colors.White));

    static T Frozen<T>(T f) where T : Freezable { f.Freeze(); return f; }

    public LogoView() => RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);

    protected override void OnRender(DrawingContext dc)
    {
        double t = _time;
        double cx = ActualWidth / 2, cy = ActualHeight / 2;
        double pulse = LogoSpec.PulseAt(t);
        double k = LogoSize / 100 * (1 + 0.045 * pulse);
        Point P(Point p) { var s = LogoSpec.Skew(p); return new Point(cx + (s.X - 50) * k, cy + (s.Y - 50) * k); }

        double z = LogoSpec.ZAt(t), bar = LogoSpec.BarAt(t), stem = LogoSpec.StemAt(t);
        var zGeo = Partial(LogoSpec.Z, z, P, out var zTip);
        var barGeo = Partial(LogoSpec.Bar, bar, P, out var barTip);
        var stemGeo = Partial(LogoSpec.Stem, stem, P, out var stemTip);
        double w = LogoSpec.Stroke * k;

        if (Layer == Kind.Glow)
        {
            // Copie épaisse et colorée : le flou de l'élément en fait un halo.
            var pen = MakePen(new SolidColorBrush(Color.FromArgb((byte)(150 + 105 * pulse), 0x3F, 0x9C, 0xFF)), w * 1.7);
            Draw(dc, zGeo, pen);
            Draw(dc, barGeo, pen);
            Draw(dc, stemGeo, pen);
            Spark(dc, z, zTip, w * 2.6);
            Spark(dc, bar, barTip, w * 2.6);
            Spark(dc, stem, stemTip, w * 2.6);
            return;
        }

        // Ondes « Bluetooth » qui partent du logo une fois complet.
        for (int i = 0; i < 3; i++)
        {
            double u = LogoSpec.RippleAt(i, t);
            if (u < 0) continue;
            double e = LogoSpec.OutCubic(u);
            double r = LogoSize * (0.42 + 0.5 * e);
            var ring = new Pen(new SolidColorBrush(Color.FromArgb((byte)(120 * (1 - u)), 0x4F, 0x8C, 0xFF)), 1.5 + 1.5 * (1 - u));
            dc.DrawEllipse(null, ring, new Point(cx, cy), r, r);
        }

        // Particules de lumière.
        double unit = LogoSize / 100;
        for (int i = 0; i < LogoSpec.Particles; i++)
        {
            if (!LogoSpec.Particle(i, t, out double px, out double py, out double ps, out double pa)) continue;
            var c = i % 3 == 0 ? Color.FromArgb((byte)(255 * pa), 255, 255, 255) : Color.FromArgb((byte)(255 * pa), 0x7F, 0xD8, 0xFF);
            var halo = new RadialGradientBrush(c, Color.FromArgb(0, c.R, c.G, c.B));
            double rr = ps * unit * 1.6;
            dc.DrawEllipse(halo, null, new Point(cx + px * unit, cy + py * unit), rr, rr);
        }

        var grad = new LinearGradientBrush(LogoSpec.Blue, LogoSpec.Cyan, P(LogoSpec.Z[0]), P(LogoSpec.Z[3])) { MappingMode = BrushMappingMode.Absolute };
        var zPen = MakePen(grad, w);
        var tPen = MakePen(White, w);
        double real = LogoSpec.RealAt(t), line = LogoSpec.LineAt(t);
        if (line > 0)
        {
            dc.PushOpacity(line);
            Draw(dc, zGeo, zPen);
            Draw(dc, barGeo, tPen);
            Draw(dc, stemGeo, tPen);
            dc.Pop();
        }
        if (real > 0)
        {
            double side = LogoSpec.RealSize * k;
            dc.PushOpacity(real);
            dc.DrawImage(Real, new Rect(cx - side / 2, cy - side / 2, side, side));
            dc.Pop();
        }

        // Reflet : une bande claire qui traverse les traits en diagonale.
        double s = LogoSpec.ShineAt(t);
        if (s >= 0)
        {
            var clip = new GeometryGroup { FillRule = FillRule.Nonzero };
            foreach (var g in new[] { zGeo, barGeo, stemGeo })
                if (g != null) clip.Children.Add(g.GetWidenedPathGeometry(zPen));
            double span = LogoSize * 1.6;
            double x = cx - span / 2 + span * s;
            var band = new LinearGradientBrush
            {
                MappingMode = BrushMappingMode.Absolute,
                StartPoint = new Point(x - LogoSize * 0.22, cy - LogoSize * 0.2),
                EndPoint = new Point(x + LogoSize * 0.22, cy + LogoSize * 0.2),
                GradientStops =
                {
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 0),
                    new GradientStop(Color.FromArgb(200, 255, 255, 255), 0.5),
                    new GradientStop(Color.FromArgb(0, 255, 255, 255), 1),
                },
            };
            dc.PushClip(clip);
            dc.DrawRectangle(band, null, new Rect(cx - LogoSize, cy - LogoSize, LogoSize * 2, LogoSize * 2));
            dc.Pop();
        }

        Spark(dc, z, zTip, w * 1.25);
        Spark(dc, bar, barTip, w * 1.25);
        Spark(dc, stem, stemTip, w * 1.25);
    }

    static Pen MakePen(Brush b, double w) => new(b, w) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round };

    static void Draw(DrawingContext dc, Geometry? g, Pen pen)
    {
        if (g != null) dc.DrawGeometry(null, pen, g);
    }

    /// <summary>Étincelle au bout du trait pendant qu'il se dessine.</summary>
    static void Spark(DrawingContext dc, double progress, Point tip, double r)
    {
        if (progress <= 0 || progress >= 0.999) return;
        double a = Math.Min(1, Math.Min(progress, 1 - progress) * 8);
        var b = new RadialGradientBrush
        {
            GradientStops =
            {
                new GradientStop(Color.FromArgb((byte)(255 * a), 255, 255, 255), 0),
                new GradientStop(Color.FromArgb((byte)(170 * a), 0x7F, 0xE8, 0xFF), 0.35),
                new GradientStop(Color.FromArgb(0, 0x4F, 0x8C, 0xFF), 1),
            },
        };
        dc.DrawEllipse(b, null, tip, r, r);
    }

    /// <summary>Début d'une ligne brisée : la fraction <paramref name="f"/> de sa longueur (au-delà de 1 : prolongée).</summary>
    static Geometry? Partial(Point[] pts, double f, Func<Point, Point> map, out Point tip)
    {
        tip = map(pts[0]);
        if (f <= 0.0005) return null;
        double total = 0;
        for (int i = 1; i < pts.Length; i++) total += (pts[i] - pts[i - 1]).Length;
        double left = total * f;
        var fig = new PathFigure { StartPoint = map(pts[0]), IsFilled = false };
        for (int i = 1; i < pts.Length; i++)
        {
            var seg = pts[i] - pts[i - 1];
            double len = seg.Length;
            bool last = i == pts.Length - 1;
            if (left <= len || last)
            {
                var end = pts[i - 1] + seg * (left / len);
                tip = map(end);
                fig.Segments.Add(new LineSegment(tip, true));
                break;
            }
            fig.Segments.Add(new LineSegment(map(pts[i]), true));
            left -= len;
        }
        return new PathGeometry(new[] { fig });
    }
}
