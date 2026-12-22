using System;
using System.Linq;
using System.Threading;
using System.Windows;
using Forms = System.Windows.Forms;

namespace Relais;

public partial class App : Application
{
    Mutex? _single;
    Link? _link;
    MainWindow? _window;
    Forms.NotifyIcon? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        _single = new Mutex(true, @"Local\PrimeSyntax.Relais", out bool firstInstance);
        if (!firstInstance)
        {
            // Une autre instance tourne déjà : on lui demande de s'afficher.
            using var show = EventWaitHandle.OpenExisting(@"Local\PrimeSyntax.Relais.Show");
            show.Set();
            Shutdown();
            return;
        }

        _link = new Link();
        _window = new MainWindow(_link);

        var showEvt = new EventWaitHandle(false, EventResetMode.AutoReset, @"Local\PrimeSyntax.Relais.Show");
        new Thread(() => { while (showEvt.WaitOne()) Dispatcher.BeginInvoke(ShowWindow); }) { IsBackground = true }.Start();

        var icon = GetResourceStream(new Uri("pack://application:,,,/Assets/relais.ico"))!.Stream;
        _tray = new Forms.NotifyIcon
        {
            Icon = new System.Drawing.Icon(icon),
            Text = "Relais",
            Visible = true,
            ContextMenuStrip = new Forms.ContextMenuStrip(),
        };
        _tray.ContextMenuStrip.Items.Add("Ouvrir", null, (_, _) => ShowWindow());
        _tray.ContextMenuStrip.Items.Add("Quitter", null, (_, _) => Quit());
        _tray.MouseClick += (_, a) => { if (a.Button == Forms.MouseButtons.Left) ShowWindow(); };

        if (!e.Args.Contains("--tray")) ShowWindow();
        _updater = new Updater(_link, () => Dispatcher.Invoke(Quit));
    }

    Updater? _updater;

    void ShowWindow()
    {
        if (_window == null) return;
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
