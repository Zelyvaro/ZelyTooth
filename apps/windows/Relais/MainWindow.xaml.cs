using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shapes;
using System.Windows.Threading;
using Microsoft.Win32;

namespace Relais;

public partial class MainWindow : Window
{
    const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    readonly Link _link;
    readonly DispatcherTimer _pulse;
    readonly Dictionary<int, Ellipse> _activity = new();
    bool _loading = true;
    public bool Quitting;

    internal MainWindow(Link link)
    {
        _link = link;
        InitializeComponent();
        VersionText.Text = Link.Version;
        using (var k = Registry.CurrentUser.OpenSubKey(RunKey))
            AutoStart.IsChecked = k?.GetValue("Relais") != null;
        _loading = false;

        _link.Changed += () => Dispatcher.BeginInvoke(Render);
        _pulse = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Render, (_, _) => Pulse(), Dispatcher);
        _pulse.Start();
        SourceInitialized += (_, _) => DarkTitle();
        Render();
    }

    Brush B(string key) => (Brush)FindResource(key);

    void Render()
    {
        switch (_link.State)
        {
            case LinkState.Connected:
                PhoneText.Text = _link.Phone.Length > 0 ? _link.Phone : "Téléphone";
                StateText.Text = "Connecté en USB";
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
                StateText.Text = "Branche le téléphone en USB";
                StateDot.Fill = B("Off");
                break;
        }

        DeviceList.Children.Clear();
        _activity.Clear();
        var devices = _link.Devices();
        bool first = true;
        foreach (var d in devices)
        {
            if (d.Attached) continue; // touches annexes de la manette : déjà comprises dans la manette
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
        var g = new Grid { Margin = new Thickness(0, 12, 0, 12) };
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });

        string glyph = d.Info.Kind switch
        {
            DeviceKind.Gamepad => "\uE7FC",
            DeviceKind.Mouse => "\uE962",
            _ => "\uE765",
        };
        var icon = new TextBlock
        {
            Text = glyph,
            FontFamily = (FontFamily)FindResource("Icons"),
            FontSize = 20,
            Foreground = B("Accent"),
            VerticalAlignment = VerticalAlignment.Center,
            Width = 26,
        };
        g.Children.Add(icon);

        string sub = d.Info.Kind switch
        {
            DeviceKind.Gamepad when d.Sink == null => "Pilote ViGEmBus manquant",
            DeviceKind.Gamepad => "Manette Xbox 360",
            DeviceKind.Mouse => "Souris",
            _ => "Clavier",
        };
        if (!d.Exclusive) sub += " · partagé avec le téléphone";
        var texts = new StackPanel { Margin = new Thickness(14, 0, 8, 0), VerticalAlignment = VerticalAlignment.Center };
        texts.Children.Add(new TextBlock { Text = d.Info.Name, FontSize = 14, FontWeight = FontWeights.SemiBold, TextTrimming = TextTrimming.CharacterEllipsis });
        texts.Children.Add(new TextBlock { Text = sub, FontSize = 12, Foreground = B("Muted"), Margin = new Thickness(0, 3, 0, 0) });
        Grid.SetColumn(texts, 1);
        g.Children.Add(texts);

        var dot = new Ellipse { Width = 8, Height = 8, Fill = B("Off"), VerticalAlignment = VerticalAlignment.Center };
        Grid.SetColumn(dot, 2);
        g.Children.Add(dot);
        _activity[d.Info.Id] = dot;
        return g;
    }

    /// <summary>Point d'activité : s'allume à chaque entrée reçue, pour vérifier la manette d'un coup d'œil.</summary>
    void Pulse()
    {
        if (!IsVisible || _activity.Count == 0) return;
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
        if (AutoStart.IsChecked == true) k.SetValue("Relais", $"\"{Environment.ProcessPath}\" --tray");
        else k.DeleteValue("Relais", false);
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
