using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace ZelyTooth;

public partial class MainWindow : Window
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    readonly Link _link;
    readonly DispatcherTimer _pulse;
    readonly Dictionary<int, Ellipse> _activity = new();
    readonly HashSet<string> _open = new();
    bool _loading = true, _dragging, _guide;
    int _brand;
    public bool Quitting;

    internal MainWindow(Link link)
    {
        _link = link;
        InitializeComponent();
        VersionText.Text = Link.Version;
        Header.Children.Insert(0, new LogoView { LogoSize = 38, Width = 40, Height = 40, Margin = new Thickness(-4, 0, 10, 0), VerticalAlignment = VerticalAlignment.Center });
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
            AutoStart.IsChecked = k?.GetValue("ZelyTooth") != null;
        _loading = false;

        _link.Changed += () => Dispatcher.BeginInvoke(Render);
        _pulse = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Render, (_, _) => Pulse(), Dispatcher);
        _pulse.Start();
        SourceInitialized += (_, _) => DarkTitle();
        Render();
        RenderTabs();
    }

    Updater? _updater;

    internal void Attach(Updater u)
    {
        _updater = u;
        u.Changed += () => Dispatcher.BeginInvoke(RenderUpdate);
    }

    void RenderUpdate()
    {
        if (_updater == null) return;
        var (state, color) = _updater.Phase switch
        {
            UpdatePhase.Downloading => ($"Téléchargement {(int)(_updater.Progress * 100)} %", "Accent"),
            UpdatePhase.WaitingGame => ("Installée après ta partie", "Accent"),
            UpdatePhase.Ready => ("Installation dans 30 s", "Accent"),
            UpdatePhase.Installing => ("Installation…", "Accent"),
            UpdatePhase.Failed => (_updater.Failure, "Warn"),
            _ => ("", ""),
        };
        if (state.Length == 0) { UpdateCard.Visibility = Visibility.Collapsed; return; }
        UpdateTitle.Text = _updater.Target.Length > 0 ? $"Mise à jour {_updater.Target}" : "Mise à jour";
        UpdateState.Text = state;
        UpdateFill.Background = B(color);
        UpdateScale.ScaleX = _updater.Phase == UpdatePhase.Failed ? 1 : _updater.Progress;
        UpdateCard.Visibility = Visibility.Visible;
    }

    /// <summary>Juste après une mise à jour : la carte le confirme quelques secondes.</summary>
    internal void ShowUpdated(string before)
    {
        UpdateTitle.Text = $"Mis à jour · {before} → {Link.Version}";
        UpdateState.Text = "";
        UpdateFill.Background = B("Ok");
        UpdateScale.ScaleX = 1;
        UpdateCard.Visibility = Visibility.Visible;
        var t = new DispatcherTimer { Interval = TimeSpan.FromSeconds(10) };
        t.Tick += (_, _) => { t.Stop(); if (_updater?.Phase is null or UpdatePhase.None) UpdateCard.Visibility = Visibility.Collapsed; };
        t.Start();
    }

    void RenderTabs()
    {
        TabHost.Child = Segmented(new[] { "Appareils", "Guide" }, _guide ? 1 : 0, i =>
        {
            _guide = i == 1;
            DevicesPage.Visibility = _guide ? Visibility.Collapsed : Visibility.Visible;
            GuidePage.Visibility = _guide ? Visibility.Visible : Visibility.Collapsed;
            if (_guide) RenderGuide();
            Scroller.ScrollToTop();
            RenderTabs();
        });
    }

    /// <summary>Guide : marque du téléphone, puis les quatre étapes.</summary>
    void RenderGuide()
    {
        GuidePage.Children.Clear();
        var brands = new WrapPanel();
        for (int i = 0; i < Guide.Brands.Length; i++)
        {
            int idx = i;
            bool on = i == _brand;
            var chip = new Border
            {
                Background = on ? B("Accent") : B("Card"),
                BorderBrush = on ? B("Accent") : B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(15),
                Padding = new Thickness(12, 5, 12, 6),
                Margin = new Thickness(0, 0, 8, 8),
                Cursor = on ? null : System.Windows.Input.Cursors.Hand,
                Child = new TextBlock { Text = Guide.Brands[i].Name, FontSize = 12, FontWeight = FontWeights.SemiBold, Foreground = on ? B("Text") : B("Muted") },
            };
            if (!on) chip.MouseLeftButtonUp += (_, _) => { _brand = idx; RenderGuide(); };
            brands.Children.Add(chip);
        }
        GuidePage.Children.Add(brands);

        int n = 0;
        foreach (var (title, lines) in Guide.Steps(Guide.Brands[_brand]))
        {
            n++;
            var g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.Children.Add(new Border
            {
                Width = 26,
                Height = 26,
                CornerRadius = new CornerRadius(13),
                BorderBrush = B("Accent"),
                BorderThickness = new Thickness(1.5),
                VerticalAlignment = VerticalAlignment.Top,
                Child = new TextBlock { Text = n.ToString(), FontSize = 12.5, FontWeight = FontWeights.SemiBold, Foreground = B("Accent"), HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center },
            });
            var texts = new StackPanel { Margin = new Thickness(14, 3, 0, 0) };
            texts.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 0, 4) });
            foreach (var l in lines)
                texts.Children.Add(new TextBlock { Text = Guide.Fr(l), FontSize = 12.5, Foreground = B("Muted"), TextWrapping = TextWrapping.Wrap, LineHeight = 18, Margin = new Thickness(0, 3, 0, 0) });
            Grid.SetColumn(texts, 1);
            g.Children.Add(texts);
            GuidePage.Children.Add(new Border
            {
                Background = B("Card"),
                BorderBrush = B("Line"),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(14),
                Padding = new Thickness(16, 14, 16, 16),
                Margin = new Thickness(0, n == 1 ? 6 : 10, 0, 0),
                Child = g,
            });
        }
        GuidePage.Children.Add(new TextBlock { Text = Guide.Fr(Guide.Search), FontSize = 12, Foreground = B("Muted"), TextWrapping = TextWrapping.Wrap, Margin = new Thickness(4, 14, 0, 0) });
    }

    Brush B(string key) => (Brush)FindResource(key);

    void Render()
    {
        if (_dragging) return;
        switch (_link.State)
        {
            case LinkState.Connected:
                PhoneText.Text = _link.Phone.Length > 0 ? _link.Phone : "Téléphone";
                StateText.Text = ConnectedText();
                StateDot.Fill = B("Ok");
                break;
            case LinkState.Starting:
                PhoneText.Text = "Téléphone";
                StateText.Text = "Connexion…";
                StateDot.Fill = B("Accent");
                break;
            case LinkState.Unauthorized:
                PhoneText.Text = "Téléphone";
                StateText.Text = "Autorise le débogage USB sur le téléphone";
                StateDot.Fill = B("Warn");
                break;
            case LinkState.Failed:
                PhoneText.Text = "Téléphone";
                StateText.Text = _link.Detail;
                StateDot.Fill = B("Warn");
                break;
            default:
                PhoneText.Text = "Aucun téléphone";
                StateText.Text = "USB ou Wi-Fi";
                StateDot.Fill = B("Off");
                break;
        }

        DeviceList.Children.Clear();
        _activity.Clear();
        var devices = _link.Devices();
        bool first = true;
        if (_link.Speaker.Length > 0)
        {
            DeviceList.Children.Add(SpeakerRow());
            first = false;
        }
        foreach (var d in devices)
        {
            // Nœuds annexes (touches, capteurs, pavé tactile) : déjà compris dans la manette.
            if (d.Attached || d.Info.Kind is DeviceKind.Motion or DeviceKind.Touchpad) continue;
            if (!first) DeviceList.Children.Add(new Border { Height = 1, Background = B("Line") });
            first = false;
            DeviceList.Children.Add(Row(d));
        }
        if (first)
        {
            DeviceList.Children.Add(new TextBlock
            {
                Text = "Aucun appareil",
                Foreground = B("Muted"),
                FontSize = 13,
                Margin = new Thickness(0, 12, 0, 12),
            });
        }
    }

    UIElement Row(RemoteDevice d)
    {
        var g = new Grid { Margin = new Thickness(0, 12, 0, 12), Background = Brushes.Transparent };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string glyph = d.Info.Kind switch
        {
            DeviceKind.Gamepad => "\uE7FC",
            DeviceKind.Mouse => "\uE962",
            _ => "\uE765",
        };
        g.Children.Add(Glyph(glyph, 20, B("Accent")));

        var pad = d.Sink as PadSink;
        string title = pad != null ? pad.Model.Label : d.Info.Name;
        string sub = d.Info.Kind switch
        {
            DeviceKind.Gamepad when pad == null => "Pilote ViGEmBus manquant",
            DeviceKind.Gamepad => pad.Emulation == Emulation.DualShock4 ? "Vue comme DualShock 4" : "Vue comme Xbox 360",
            DeviceKind.Mouse => "Souris",
            _ => "Clavier",
        };
        if (!d.Exclusive) sub += " · partagé avec le téléphone";
        var texts = new StackPanel { Margin = new Thickness(14, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = title, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        texts.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = B("Muted"), Margin = new Thickness(0, 3, 0, 0) });
        Grid.SetColumn(texts, 1);
        g.Children.Add(texts);

        var right = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
        if (d.Battery >= 0) right.Children.Add(Battery(d, pad));
        var dot = new Ellipse { Width = 8, Height = 8, Fill = B("Off"), VerticalAlignment = VerticalAlignment.Center };
        right.Children.Add(dot);
        Grid.SetColumn(right, 2);
        g.Children.Add(right);
        _activity[d.Info.Id] = dot;

        if (pad == null) return g;

        // Manette : un clic ouvre ses réglages.
        string key = PadPrefs.Key(d.Info);
        bool open = _open.Contains(key);
        var chevron = Glyph(open ? "\uE70E" : "\uE70D", 10, B("Muted"));
        chevron.Margin = new Thickness(12, 0, 0, 0);
        chevron.Width = double.NaN;
        right.Children.Add(chevron);
        g.Cursor = System.Windows.Input.Cursors.Hand;
        g.MouseLeftButtonUp += (_, _) =>
        {
            if (!_open.Remove(key)) _open.Add(key);
            Render();
        };
        if (!open) return g;

        var box = new StackPanel();
        box.Children.Add(g);
        box.Children.Add(Settings(d, pad));
        return box;
    }

    /// <summary>Enceinte Bluetooth du téléphone : l'interrupteur y envoie le son du PC.</summary>
    UIElement SpeakerRow()
    {
        var g = new Grid { Margin = new Thickness(0, 12, 0, 12) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.Children.Add(Glyph("\uE7F5", 20, B("Accent")));

        var texts = new StackPanel { Margin = new Thickness(14, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = _link.Speaker, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        texts.Children.Add(new TextBlock
        {
            Text = _link.SpeakerPlaying ? "Son du PC" : "Enceinte",
            FontSize = 12,
            Foreground = B("Muted"),
            Margin = new Thickness(0, 3, 0, 0),
        });
        Grid.SetColumn(texts, 1);
        g.Children.Add(texts);

        var sw = new CheckBox { Style = (Style)FindResource("Switch"), IsChecked = _link.SpeakerEnabled, VerticalAlignment = VerticalAlignment.Center };
        sw.Checked += (_, _) => _link.SetSpeakerEnabled(true);
        sw.Unchecked += (_, _) => _link.SetSpeakerEnabled(false);
        Grid.SetColumn(sw, 2);
        g.Children.Add(sw);
        return g;
    }

    /// <summary>Niveau de batterie : icône + pourcentage, orange sous le seuil, vert en charge.</summary>
    UIElement Battery(RemoteDevice d, PadSink? pad)
    {
        bool charging = d.BatteryState is BatteryStatus.Charging or BatteryStatus.Full;
        int t = pad?.Settings.LowBattery ?? 20;
        var color = charging ? B("Ok") : t > 0 && d.Battery <= t ? B("Warn") : B("Muted");
        int step = Math.Clamp((int)Math.Round(d.Battery / 10.0), 0, 10);
        var p = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Center };
        var icon = Glyph(((char)((charging ? 0xEBAB : 0xEBA0) + step)).ToString(), 15, color);
        icon.Width = double.NaN;
        p.Children.Add(icon);
        p.Children.Add(new TextBlock { Text = $"{d.Battery} %", FontSize = 12, Foreground = color, Margin = new Thickness(6, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center });
        return p;
    }

    /// <summary>Réglages de la manette (les mêmes que dans l'appli du téléphone).</summary>
    UIElement Settings(RemoteDevice d, PadSink pad)
    {
        var s = pad.Settings;
        var grid = new Grid { Margin = new Thickness(40, 0, 0, 14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(128) });
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });

        void Line(string label, UIElement control)
        {
            int r = grid.RowDefinitions.Count;
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            var l = new TextBlock { Text = label, FontSize = 12.5, Foreground = B("Muted"), VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 7, 8, 7) };
            Grid.SetRow(l, r);
            grid.Children.Add(l);
            if (control is FrameworkElement fe) fe.Margin = new Thickness(0, 7, 0, 7);
            Grid.SetRow(control, r);
            Grid.SetColumn(control, 1);
            grid.Children.Add(control);
        }

        Line("Manette imitée", Segmented(new[] { "Xbox 360", "DualShock 4" }, pad.Emulation == Emulation.DualShock4 ? 1 : 0,
            i => _link.Update(d, x => x.Emulation = i == 1 ? "ds4" : "xbox360")));

        var rumble = new StackPanel { Orientation = Orientation.Horizontal };
        var test = new Border
        {
            Background = B("Bg"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Padding = new Thickness(9, 3, 9, 4),
            Margin = new Thickness(10, 0, 0, 0),
            Cursor = System.Windows.Input.Cursors.Hand,
            VerticalAlignment = VerticalAlignment.Center,
            Child = new TextBlock { Text = "Tester", FontSize = 11.5, FontWeight = FontWeights.SemiBold, Foreground = B("Text") },
        };
        test.MouseLeftButtonUp += (_, e) => { e.Handled = true; _link.TestRumble(d); };
        Line("Vibrations", RangeWith(s.Rumble, 100, v => _link.Update(d, x => x.Rumble = v), test));
        Line("Zone morte gauche", RangeWith(s.DeadzoneL, 30, v => _link.Update(d, x => x.DeadzoneL = v)));
        Line("Zone morte droite", RangeWith(s.DeadzoneR, 30, v => _link.Update(d, x => x.DeadzoneR = v)));
        Line("A/B et X/Y", Segmented(new[] { "Normal", "Inversés" }, s.Swap ? 1 : 0, i => _link.Update(d, x => x.Swap = i == 1)));
        if (d.Rgb)
        {
            Line("Barre lumineuse", Swatches(s.Color, c => _link.Update(d, x => x.Color = c)));
            Line("Luminosité", RangeWith(s.Brightness, 100, v => _link.Update(d, x => x.Brightness = v)));
        }
        if (d.PlayerLed)
            Line("LED joueur", Segmented(new[] { "Auto", "1", "2", "3", "4" }, Math.Clamp(s.Player, 0, 4), i => _link.Update(d, x => x.Player = i)));
        int[] th = { 0, 10, 20, 30 };
        int sel = Array.IndexOf(th, s.LowBattery);
        Line("Alerte batterie", Segmented(new[] { "Non", "10 %", "20 %", "30 %" }, sel < 0 ? 2 : sel, i => _link.Update(d, x => x.LowBattery = th[i])));
        return grid;
    }

    TextBlock Glyph(string glyph, double size, Brush color) => new()
    {
        Text = glyph,
        FontFamily = (FontFamily)FindResource("Icons"),
        FontSize = size,
        Foreground = color,
        VerticalAlignment = VerticalAlignment.Center,
        Width = 26,
    };

    /// <summary>Curseur + valeur ; le réglage part au relâchement (pas de rafraîchissement pendant le glissé).</summary>
    UIElement RangeWith(int value, int max, Action<int> commit, UIElement? extra = null)
    {
        var g = new Grid();
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(44) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var slider = new Slider
        {
            Style = (Style)FindResource("Range"),
            Minimum = 0,
            Maximum = max,
            Value = value,
            IsSnapToTickEnabled = true,
            TickFrequency = 1,
            LargeChange = max / 10.0,
            VerticalAlignment = VerticalAlignment.Center,
        };
        var label = new TextBlock { Text = $"{value} %", FontSize = 12, Foreground = B("Text"), HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center };
        slider.ValueChanged += (_, e) => label.Text = $"{(int)e.NewValue} %";
        slider.PreviewMouseLeftButtonDown += (_, _) => _dragging = true;
        slider.PreviewMouseLeftButtonUp += (_, e) =>
        {
            e.Handled = false;
            _dragging = false;
            int v = (int)slider.Value;
            if (v != value) commit(v);
        };
        slider.LostMouseCapture += (_, _) => _dragging = false;
        Grid.SetColumn(label, 1);
        g.Children.Add(slider);
        g.Children.Add(label);
        if (extra != null)
        {
            Grid.SetColumn(extra, 2);
            g.Children.Add(extra);
        }
        return g;
    }

    static readonly string[] Palette = { "#2F6BFF", "#00C8FF", "#2EE59D", "#FFD23F", "#FF8A00", "#FF3B47", "#FF4FD8", "#8A5CFF", "#FFFFFF" };

    UIElement Swatches(string current, Action<string> pick)
    {
        var p = new StackPanel { Orientation = Orientation.Horizontal };
        foreach (var c in Palette)
        {
            bool on = string.Equals(c, current, StringComparison.OrdinalIgnoreCase);
            var e = new Ellipse
            {
                Width = 20,
                Height = 20,
                Margin = new Thickness(0, 0, 7, 0),
                Fill = new SolidColorBrush((Color)ColorConverter.ConvertFromString(c)),
                Stroke = on ? B("Text") : B("Line"),
                StrokeThickness = on ? 2.5 : 1,
                Cursor = System.Windows.Input.Cursors.Hand,
            };
            if (!on) e.MouseLeftButtonUp += (_, ev) => { ev.Handled = true; pick(c); };
            p.Children.Add(e);
        }
        return p;
    }

    /// <summary>Choix segmenté (une option allumée en accent).</summary>
    UIElement Segmented(string[] labels, int selected, Action<int> pick)
    {
        var bar = new UniformGrid { Rows = 1, Columns = labels.Length };
        var frame = new Border
        {
            Child = bar,
            Background = B("Bg"),
            BorderBrush = B("Line"),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(8),
            Padding = new Thickness(2),
            HorizontalAlignment = HorizontalAlignment.Stretch,
        };
        for (int i = 0; i < labels.Length; i++)
        {
            int idx = i;
            bool on = i == selected;
            var seg = new Border
            {
                CornerRadius = new CornerRadius(6),
                Padding = new Thickness(6, 4, 6, 5),
                Background = on ? B("Accent") : Brushes.Transparent,
                Cursor = on ? null : System.Windows.Input.Cursors.Hand,
                Child = new TextBlock
                {
                    Text = labels[i],
                    FontSize = 11.5,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = on ? B("Text") : B("Muted"),
                    HorizontalAlignment = HorizontalAlignment.Center,
                },
            };
            if (!on) seg.MouseLeftButtonUp += (_, e) => { e.Handled = true; pick(idx); };
            bar.Children.Add(seg);
        }
        return frame;
    }

    /// <summary>Premier branchement d'un téléphone : le débogage sans fil met quelques secondes à s'allumer.</summary>
    const int WifiDelay = 10;

    string ConnectedText()
    {
        if (_link.Wifi) return "Connecté en Wi-Fi";
        if (!_link.FirstPlug) return "Connecté en USB";
        long left = WifiDelay - (Environment.TickCount64 - _link.ConnectedAt) / 1000;
        return left > 0 ? $"Connecté en USB · Wi-Fi prêt dans {left} s" : "Connecté en USB · Wi-Fi prêt, tu peux débrancher";
    }

    /// <summary>Point d'activité : s'allume à chaque entrée reçue, pour vérifier la manette d'un coup d'œil.</summary>
    void Pulse()
    {
        if (!IsVisible) return;
        if (_link.State == LinkState.Connected && !_dragging)
        {
            var t = ConnectedText();
            if (StateText.Text != t) StateText.Text = t;
        }
        if (_activity.Count == 0) return;
        long now = Environment.TickCount64;
        foreach (var d in _link.Devices())
        {
            if (!_activity.TryGetValue(d.Info.Id, out var dot)) continue;
            bool live = now - d.LastInput < 120;
            var want = live ? B("Accent") : B("Ok");
            if (dot.Fill != want) dot.Fill = want;
        }
    }

    void Minimize_Click(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;
    void Close_Click(object sender, RoutedEventArgs e) => Hide();

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!Quitting) { e.Cancel = true; Hide(); }
        base.OnClosing(e);
    }

    void AutoStart_Changed(object sender, RoutedEventArgs e)
    {
        if (_loading) return;
        using var k = Registry.CurrentUser.CreateSubKey(RunKey);
        if (AutoStart.IsChecked == true) k.SetValue("ZelyTooth", $"\"{Environment.ProcessPath}\" --tray");
        else k.DeleteValue("ZelyTooth", false);
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    void DarkTitle()
    {
        var h = new WindowInteropHelper(this).Handle;
        int on = 1;
        DwmSetWindowAttribute(h, 20, ref on, sizeof(int));        // mode sombre
        int round = 2;
        DwmSetWindowAttribute(h, 33, ref round, sizeof(int));     // coins arrondis Windows 11
    }
}
