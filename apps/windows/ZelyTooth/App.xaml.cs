using System;
using System.Linq;
using System.Threading;
using System.Windows;
using Forms = System.Windows.Forms;

namespace ZelyTooth;

public partial class App : Application
{
    Mutex? _single;
    Link? _link;
    MainWindow? _window;
    Forms.NotifyIcon? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        string id = Updater.Test ? @"Local\PrimeSyntax.ZelyTooth.Test" : @"Local\PrimeSyntax.ZelyTooth";
        _single = new Mutex(true, id, out bool firstInstance);
        if (!firstInstance)
        {
            // Une autre instance tourne déjà : on lui demande de s'afficher.
            using var show = EventWaitHandle.OpenExisting(id + ".Show");
            show.Set();
            Shutdown();
            return;
        }

        PcAudio.Recover();
        _link = new Link(start: !Updater.Test);
        _window = new MainWindow(_link);

        var showEvt = new EventWaitHandle(false, EventResetMode.AutoReset, id + ".Show");
        new Thread(() => { while (showEvt.WaitOne()) Dispatcher.BeginInvoke(() => ShowWindow()); }) { IsBackground = true }.Start();

        var icon = GetResourceStream(new Uri("pack://application:,,,/Assets/zelytooth.ico"))!.Stream;
        _tray = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(icon),
            Text = "ZelyTooth",
            Visible = true,
            ContextMenuStrip = new Forms.ContextMenuStrip(),
        };
        _tray.ContextMenuStrip.Items.Add("Ouvrir", null, (_, _) => ShowWindow());
        _tray.ContextMenuStrip.Items.Add("Quitter", null, (_, _) => Quit());
        _tray.MouseClick += (_, a) => { if (a.Button == Forms.MouseButtons.Left) ShowWindow(); };
        _tray.BalloonTipClicked += (_, _) => ShowWindow();
        _link.BatteryLow += d => Dispatcher.BeginInvoke(() =>
        {
            string name = d.Sink is PadSink p ? p.Model.Label : d.Info.Name;
            _tray?.ShowBalloonTip(6000, name, $"Batterie faible · {d.Battery} %", Forms.ToolTipIcon.Warning);
        });

        if (!e.Args.Contains("--tray")) new Splash(() => ShowWindow(fadeIn: true)).Show();
        _updater = new Updater(
            () => Dispatcher.Invoke(() => _link?.Dispose()),
            () => Dispatcher.Invoke(Quit));
        _window.Attach(_updater);
        _updater.Changed += () => Dispatcher.BeginInvoke(() =>
        {
            if (_updater.Phase == UpdatePhase.Installing)
                _tray?.ShowBalloonTip(5000, "ZelyTooth", $"Installation de la version {_updater.Target}…", Forms.ToolTipIcon.Info);
        });
        Updated();
    }

    Updater? _updater;

    /// <summary>Première ouverture après une mise à jour : on le dit.</summary>
    void Updated()
    {
        var file = System.IO.Path.Combine(Updater.Dir, "version.txt");
        string before = "";
        try { before = System.IO.File.ReadAllText(file).Trim(); } catch { }
        if (before == Link.Version) return;
        try
        {
            System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
            System.IO.File.WriteAllText(file, Link.Version);
        }
        catch { }
        if (before.Length == 0) return;
        Updater.Log($"démarré en {Link.Version} (avant : {before})");
        _window?.ShowUpdated(before);
        _tray?.ShowBalloonTip(5000, "ZelyTooth", $"Mis à jour : {before} → {Link.Version}", Forms.ToolTipIcon.Info);
    }

    void ShowWindow() => ShowWindow(false);

    void ShowWindow(bool fadeIn)
    {
        if (_window == null) return;
        if (fadeIn && !_window.IsVisible)
        {
            _window.Opacity = 0;
            _window.BeginAnimation(UIElement.OpacityProperty, new System.Windows.Media.Animation.DoubleAnimation(1, TimeSpan.FromMilliseconds(260)));
        }
        _window.Show();
        if (_window.WindowState == WindowState.Minimized) _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    void Quit()
    {
        if (_window != null) { _window.Quitting = true; _window.Close(); }
        if (_tray != null) { _tray.Visible = false; _tray.Dispose(); }
        _link?.Dispose();
        Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _link?.Dispose();
        _single?.Dispose();
        base.OnExit(e);
    }
}
