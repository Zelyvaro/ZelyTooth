using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using Nefarius.ViGEm.Client;

namespace Relais;

enum LinkState { NoPhone, Unauthorized, Starting, Connected, Failed }

sealed class RemoteDevice
{
    public required DeviceInfo Info;
    public ISink? Sink;
    public bool Exclusive;
    public long LastInput;
    /// <summary>Nœud annexe rattaché à une manette (touches Vue / Xbox de la manette Xbox en Bluetooth).</summary>
    public bool Attached;
}

/// <summary>
/// Lien USB avec le téléphone : lance le service Android par ADB, ouvre un tunnel (adb forward) et applique
/// chaque paquet reçu directement sur ce fil, sans passer par l'interface, pour garder la latence minimale.
/// </summary>
sealed class Link : IDisposable
{
    const string Package = "com.primesyntax.relais";
    const string RemoteApk = "/data/local/tmp/relais.apk";
    const string ServerClass = "com.primesyntax.relais.server.Server";

    public static readonly string Version = typeof(Link).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";
    static readonly string LocalApk = Path.Combine(AppContext.BaseDirectory, "relais.apk");

    public event Action? Changed;
    public LinkState State { get; private set; } = LinkState.NoPhone;
    public string Phone { get; private set; } = "";
    public string Detail { get; private set; } = "";
    public bool GamepadDriver => _vigem != null;

    readonly object _lock = new();
    readonly Dictionary<int, RemoteDevice> _devices = new();
    readonly HashSet<string> _installTried = new();
    readonly Thread _thread;
    readonly ViGEmClient? _vigem;
    volatile bool _stop;
    Process? _server;
    TcpClient? _tcp;
    (string Serial, int Port)? _forward;

    public Link()
    {
        try { _vigem = new ViGEmClient(); } catch { _vigem = null; }
        _thread = new Thread(Loop) { IsBackground = true, Name = "relais-link", Priority = ThreadPriority.Highest };
        _thread.Start();
    }

    public List<RemoteDevice> Devices()
    {
        lock (_lock) return _devices.Values.OrderBy(d => d.Info.Kind).ThenBy(d => d.Info.Id).ToList();
    }

    void Set(LinkState s, string phone = "", string detail = "")
    {
        if (State == s && Phone == phone && Detail == detail) return;
        State = s; Phone = phone; Detail = detail;
        Changed?.Invoke();
    }

    void Loop()
    {
        while (!_stop)
        {
            try
            {
                var phones = Adb.Devices();
                var ready = phones.FirstOrDefault(p => p.State == Adb.State.Device);
                if (ready.Serial == null)
                {
                    Set(phones.Any(p => p.State == Adb.State.Unauthorized) ? LinkState.Unauthorized : LinkState.NoPhone);
                    Sleep(1000);
                    continue;
                }
                Session(ready.Serial);
            }
            catch (Exception e)
            {
                Set(LinkState.Failed, Phone, e.Message);
            }
            Cleanup();
            Sleep(800);
        }
        Cleanup();
    }

    void Session(string serial)
    {
        Set(LinkState.Starting, Phone);
        if (!File.Exists(LocalApk)) { Set(LinkState.Failed, "", "relais.apk introuvable"); Sleep(5000); return; }

        var push = Adb.Run(30000, "-s", serial, "push", LocalApk, RemoteApk);
        if (push.Code != 0) throw new IOException("Envoi du service impossible");

        // Un éventuel ancien service (session précédente) libère la socket.
        Adb.Run(5000, "-s", serial, "shell", "pkill -f '[r]elais.server.Server'");

        var psi = Adb.Info("-s", serial, "shell", $"CLASSPATH={RemoteApk} exec app_process / {ServerClass} {Version}");
        _server = Process.Start(psi)!;
        string? first = null;
        var readyEvt = new ManualResetEventSlim();
        _server.OutputDataReceived += (_, e) => { if (e.Data != null && first == null) { first = e.Data; readyEvt.Set(); } };
        _server.ErrorDataReceived += (_, e) => { if (e.Data != null) Debug.WriteLine("relais-server: " + e.Data); };
        _server.BeginOutputReadLine();
        _server.BeginErrorReadLine();
        if (!readyEvt.Wait(8000) || first == null || !first.Contains("prêt"))
            throw new IOException("Le service du téléphone n'a pas démarré");

        var fwd = Adb.Run(5000, "-s", serial, "forward", "tcp:0", "localabstract:relais");
        if (fwd.Code != 0 || !int.TryParse(fwd.Output.Trim(), out int port)) throw new IOException("Tunnel USB impossible");
        _forward = (serial, port);

        _tcp = new TcpClient { NoDelay = true, ReceiveBufferSize = 64 * 1024 };
        _tcp.Connect("127.0.0.1", port);
        var stream = _tcp.GetStream();

        // Mise à jour de l'appli du téléphone en arrière-plan (une fois par lancement).
        MaybeInstall(serial);

        Read(stream);
    }

    void Read(NetworkStream s)
    {
        var header = new byte[5];
        byte[] payload = new byte[4096];
        var events = new InputEvent[256];
        while (!_stop)
        {
            ReadExact(s, header, 5);
            int type = header[0];
            int len = header[1] | (header[2] << 8) | (header[3] << 16) | (header[4] << 24);
            if (len < 0 || len > 1 << 20) throw new IOException("Flux invalide");
            if (payload.Length < len) payload = new byte[len];
            ReadExact(s, payload, len);
            var span = new ReadOnlySpan<byte>(payload, 0, len);
            switch (type)
            {
                case Msg.Hello:
                {
                    var r = new SpanReader(span);
                    r.U16();
                    r.Str();
                    Set(LinkState.Connected, r.Str());
                    break;
                }
                case Msg.Add: OnAdd(DeviceInfo.Parse(span)); break;
                case Msg.Remove: OnRemove(span[0] | (span[1] << 8)); break;
                case Msg.Grab:
                {
                    int id = span[0] | (span[1] << 8);
                    lock (_lock) if (_devices.TryGetValue(id, out var d)) d.Exclusive = span[2] != 0;
                    Changed?.Invoke();
                    break;
                }
                case Msg.Frame:
                {
                    int id = span[0] | (span[1] << 8);
                    int n = Math.Min(span[2] | (span[3] << 8), events.Length);
                    for (int i = 0; i < n; i++)
                    {
                        int o = 4 + i * 8;
                        events[i] = new InputEvent(
                            (ushort)(span[o] | (span[o + 1] << 8)),
                            (ushort)(span[o + 2] | (span[o + 3] << 8)),
                            span[o + 4] | (span[o + 5] << 8) | (span[o + 6] << 16) | (span[o + 7] << 24));
                    }
                    OnFrame(id, new ReadOnlySpan<InputEvent>(events, 0, n));
                    break;
                }
            }
        }
    }

    void OnAdd(DeviceInfo info)
    {
        var dev = new RemoteDevice { Info = info };
        try
        {
            switch (info.Kind)
            {
                case DeviceKind.Gamepad:
                    if (_vigem != null) dev.Sink = new GamepadSink(_vigem, info);
                    break;
                case DeviceKind.Mouse:
                    dev.Sink = new MouseSink();
                    break;
                case DeviceKind.Keys:
                    dev.Attached = SiblingPad(info) != null;
                    if (!dev.Attached) dev.Sink = new KeyboardSink();
                    break;
            }
        }
        catch (Exception e)
        {
            Debug.WriteLine("relais: " + e.Message);
        }
        lock (_lock)
        {
            _devices[info.Id] = dev;
            // Une manette arrivée après son nœud annexe : on rattache l'annexe.
            if (info.Kind == DeviceKind.Gamepad)
                foreach (var other in _devices.Values)
                    if (other.Info.Kind == DeviceKind.Keys && !other.Attached && SameDevice(other.Info, info))
                    {
                        other.Sink?.Dispose();
                        other.Sink = null;
                        other.Attached = true;
                    }
        }
        Changed?.Invoke();
    }

    void OnRemove(int id)
    {
        RemoteDevice? d;
        lock (_lock) { _devices.Remove(id, out d); }
        d?.Sink?.Dispose();
        Changed?.Invoke();
    }

    void OnFrame(int id, ReadOnlySpan<InputEvent> events)
    {
        RemoteDevice? d;
        lock (_lock) _devices.TryGetValue(id, out d);
        if (d == null) return;
        d.LastInput = Environment.TickCount64;
        if (d.Attached)
        {
            var pad = SiblingPad(d.Info);
            if (pad?.Sink is GamepadSink g)
            {
                pad.LastInput = d.LastInput;
                Span<InputEvent> keep = stackalloc InputEvent[events.Length];
                int n = 0;
                foreach (var e in events) if (e.Type == 1 && g.Handles(e.Code)) keep[n++] = e;
                if (n > 0) g.Apply(keep[..n]);
            }
            return;
        }
        d.Sink?.Apply(events);
    }

    RemoteDevice? SiblingPad(DeviceInfo info)
    {
        lock (_lock)
            return _devices.Values.FirstOrDefault(o => o.Info.Kind == DeviceKind.Gamepad && SameDevice(o.Info, info));
    }

    static bool SameDevice(DeviceInfo a, DeviceInfo b)
    {
        if (a.Vendor != b.Vendor || a.Product != b.Product) return false;
        return a.Uniq.Length == 0 || b.Uniq.Length == 0 || a.Uniq == b.Uniq;
    }

    void MaybeInstall(string serial)
    {
        lock (_installTried) if (!_installTried.Add(serial)) return;
        ThreadPool.QueueUserWorkItem(_ =>
        {
            var v = typeof(Link).Assembly.GetName().Version!;
            int wanted = v.Major * 10000 + v.Minor * 100 + v.Build;
            var r = Adb.Run(10000, "-s", serial, "shell", $"pm list packages --show-versioncode {Package}");
            var m = Regex.Match(r.Output, Regex.Escape("package:" + Package) + @"\s+versionCode:(\d+)");
            if (m.Success && int.Parse(m.Groups[1].Value) >= wanted) return;
            var inst = Adb.Run(180000, "-s", serial, "install", "-r", LocalApk);
            // Xiaomi : « Installer via USB » désactivé → l'APK est déposé dans Téléchargements, à installer d'un tap.
            if (inst.Code != 0)
                Adb.Run(30000, "-s", serial, "push", LocalApk, "/sdcard/Download/Relais.apk");
        });
    }

    static void ReadExact(NetworkStream s, byte[] buf, int len)
    {
        int got = 0;
        while (got < len)
        {
            int n = s.Read(buf, got, len - got);
            if (n <= 0) throw new IOException("Téléphone déconnecté");
            got += n;
        }
    }

    void Cleanup()
    {
        List<RemoteDevice> old;
        lock (_lock) { old = _devices.Values.ToList(); _devices.Clear(); }
        foreach (var d in old) d.Sink?.Dispose();
        try { _tcp?.Dispose(); } catch { }
        _tcp = null;
        if (_server != null)
        {
            try { if (!_server.HasExited) _server.Kill(true); } catch { }
            _server.Dispose();
            _server = null;
        }
        if (_forward is { } f)
        {
            Adb.Run(3000, "-s", f.Serial, "forward", "--remove", "tcp:" + f.Port);
            _forward = null;
        }
        if (old.Count > 0) Changed?.Invoke();
    }

    void Sleep(int ms)
    {
        for (int i = 0; i < ms / 100 && !_stop; i++) Thread.Sleep(100);
    }

    public void Dispose()
    {
        if (_stop) return;
        _stop = true;
        try { _tcp?.Dispose(); } catch { }
        _thread.Join(3000);
        _vigem?.Dispose();
    }
}
