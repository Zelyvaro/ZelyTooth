using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;

namespace ZelyTooth;

/// <summary>
/// Animation de démarrage : le Z se trace avec une étincelle, le T le rejoint et rebondit, le logo s'illumine,
/// des ondes partent, un reflet le balaie, puis le nom apparaît lettre par lettre. Un clic la passe.
/// </summary>
sealed class Splash : Window
{
    const string Name_ = "ZelyTooth";

    readonly Action _done;
    readonly Stopwatch _clock = new();
    readonly LogoView _glow, _crisp;
    readonly Border _card;
    readonly Ellipse _halo;
    readonly List<TextBlock> _letters = new();
    readonly ScaleTransform _scale = new(1, 1);
    double _skip;
    bool _finished;

    public Splash(Action done)
    {
        _done = done;
        Title = "ZelyTooth";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Width = 500;
        Height = 420;
        ShowActivated = true;
        UseLayoutRounding = true;
        Opacity = 0;
        Icon = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Assets/zelytooth.ico"));

        var bg = (Brush)Application.Current.FindResource("Bg");
        var line = (Brush)Application.Current.FindResource("Line");
        var root = new Grid();
        _halo = new Ellipse
        {
            Width = 360,
            Height = 360,
            IsHitTestVisible = false,
            VerticalAlignment = VerticalAlignment.Top,
            Margin = new Thickness(0, -10, 0, 0),
            Fill = new RadialGradientBrush(Color.FromArgb(80, 0x4F, 0x8C, 0xFF), Color.FromArgb(0, 0x4F, 0x8C, 0xFF)),
        };
        _glow = new LogoView { Layer = LogoView.Kind.Glow, LogoSize = 150, Height = 280, VerticalAlignment = VerticalAlignment.Top, Effect = new BlurEffect { Radius = 22, KernelType = KernelType.Gaussian } };
        _crisp = new LogoView { LogoSize = 150, Height = 280, VerticalAlignment = VerticalAlignment.Top };
        var word = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(0, 0, 0, 44) };
        foreach (char c in Name_)
        {
            var tb = new TextBlock
            {
                Text = c.ToString(),
                FontSize = 30,
                FontWeight = FontWeights.SemiBold,
                FontFamily = (FontFamily)Application.Current.FindResource("Ui"),
                Foreground = (Brush)Application.Current.FindResource("Text"),
                Margin = new Thickness(0.5, 0, 0.5, 0),
                Opacity = 0,
                RenderTransform = new TranslateTransform(0, 14),
            };
            _letters.Add(tb);
            word.Children.Add(tb);
        }
        root.Children.Add(_halo);
        root.Children.Add(_glow);
        root.Children.Add(_crisp);
        root.Children.Add(word);

        _card = new Border
        {
            Margin = new Thickness(30),
            CornerRadius = new CornerRadius(26),
            Background = bg,
            BorderBrush = line,
            BorderThickness = new Thickness(1),
            ClipToBounds = true,
            Child = root,
            RenderTransformOrigin = new Point(0.5, 0.5),
            RenderTransform = _scale,
            Effect = new DropShadowEffect { BlurRadius = 34, ShadowDepth = 0, Opacity = 0.55, Color = Colors.Black },
        };
        Content = _card;

        MouseLeftButtonUp += (_, _) => Skip();
        KeyDown += (_, _) => Skip();
        Loaded += (_, _) =>
        {
            _clock.Start();
            CompositionTarget.Rendering += OnFrame;
        };
    }

    void Skip()
    {
        double t = Now();
        if (t < LogoSpec.Hold) _skip += LogoSpec.Hold - t;
    }

    double Now() => _clock.Elapsed.TotalSeconds + _skip;

    void OnFrame(object? sender, EventArgs e)
    {
        double t = Now();
        _glow.Time = t;
        _crisp.Time = t;

        double pulse = LogoSpec.PulseAt(t);
        _glow.Opacity = 0.55 + 0.45 * pulse;
        _halo.Opacity = LogoSpec.OutCubic(LogoSpec.Clamp01(t / 0.6)) * (0.55 + 0.45 * pulse);
        for (int j = 0; j < _letters.Count; j++)
        {
            double u = LogoSpec.LetterAt(j, t);
            _letters[j].Opacity = u;
            ((TranslateTransform)_letters[j].RenderTransform).Y = (1 - u) * 14;
        }

        // Entrée : fondu + léger zoom ; sortie : fondu + zoom vers l'avant.
        double appear = LogoSpec.OutCubic(LogoSpec.Clamp01(t / 0.22));
        double leave = LogoSpec.Clamp01((t - LogoSpec.Hold) / LogoSpec.FadeOut);
        Opacity = appear * (1 - leave * leave);
        double s = 0.96 + 0.04 * appear + 0.04 * leave;
        _scale.ScaleX = _scale.ScaleY = s;

        if (leave >= 1 && !_finished)
        {
            _finished = true;
            CompositionTarget.Rendering -= OnFrame;
            _done();
            Close();
        }
    }
}
