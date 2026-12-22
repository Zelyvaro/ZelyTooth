using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using Nefarius.ViGEm.Client;

namespace ZelyTooth;

enum LinkState { NoPhone, Unauthorized, Starting, Connected, Failed }

sealed class RemoteDevice
{
    public required DeviceInfo Info;
    public ISink? Sink;
    public bool Exclusive;
    public long LastInput;
    /// <summary>Nœud annexe rattaché à une manette (touches multimédia, capteurs de mouvement, pavé tactile).</summary>
    public bool Attached;
    /// <summary>Batterie en % (-1 inconnue) et état (BatteryStatus).</summary>
    public int Battery = -1, BatteryState;
    public bool Rgb, PlayerLed;
    public bool Warned;
}

/// <summary>
/// Lien USB avec le téléphone : lance le service Android par ADB, ouvre un tunnel (adb forward) et applique
/// chaque paquet reçu directement sur ce fil, sans passer par l'interface, pour garder la latence minimale.
/// </summary>
sealed class Link : IDisposable
{
    const string Package = "com.primesyntax.zelytooth";
    const string RemoteApk = "/data/local/tmp/zelytooth.apk";
    const string ServerClass = "com.primesyntax.zelytooth.server.Server";

    public static readonly string Version = typeof(Link).Assembly.GetName().Version is { } v ? $"{v.Major}.{v.Minor}.{v.Build}" : "0.0.0";
    static readonly string LocalApk = Path.Combine(AppContext.BaseDirectory, "zelytooth.apk");

    public event Action? Changed;
    /// <summary>Batterie passée sous le seuil choisi pour cette manette.</summary>
    public event Action<RemoteDevice>? BatteryLow;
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
    NetworkStream? _stream;
    readonly object _writeLock = new();
    (string Serial, int Port)? _forward;

    public Link()
    {
        try { _vigem = new ViGEmClient(); } catch { _vigem = null; }
        _thread = new Thread(Loop) { IsBackground = true, Name = "zelytooth-link", Priority = ThreadPriority.Highest };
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
        if (!File.Exists(LocalApk)) { Set(LinkState.Failed, "", "zelytooth.apk introuvable"); Sleep(5000); return; }

        var push = Adb.Run(30000, "-s", serial, "push", LocalApk, RemoteApk);
        if (push.Code != 0) throw new IOException("Envoi du service impossible");

        // Un éventuel ancien service (session précédente) libère la socket.
        Adb.Run(5000, "-s", serial, "shell", "pkill -f '[z]elytooth.server.Server'");

        var psi = Adb.Info("-s", serial, "shell", $"CLASSPATH={RemoteApk} exec app_process / {ServerClass} {Version}");
        _server = Process.Start(psi)!;
        string? first = null;
        var readyEvt = new ManualResetEventSlim();
        _server.OutputDataReceived += (_, e) => { if (e.Data != null && first == null) { first = e.Data; readyEvt.Set(); } };
        _server.ErrorDataReceived += (_, e) => { if (e.Data != null) Debug.WriteLine("zelytooth-server: " + e.Data); };
        _server.BeginOutputReadLine();
        _server.BeginErrorReadLine();
        if (!readyEvt.Wait(8000) || first == null || !first.Contains("prêt"))
            throw new IOException("Le service du téléphone n'a pas démarré");

        var fwd = Adb.Run(5000, "-s", serial, "forward", "tcp:0", "localabstract:zelytooth");
        if (fwd.Code != 0 || !int.TryParse(fwd.Output.Trim(), out int port)) throw new IOException("Tunnel USB impossible");
        _forward = (serial, port);

        _tcp = new TcpClient { NoDelay = true, ReceiveBufferSize = 64 * 1024 };
        _tcp.Connect("127.0.0.1", port);
        var stream = _stream = _tcp.GetStream();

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
                case Msg.Battery:
                {
                    int id = span[0] | (span[1] << 8);
                    OnBattery(id, (sbyte)span[2], span[3]);
                    break;
                }
                case Msg.Caps:
                {
                    int id = span[0] | (span[1] << 8);
                    lock (_lock)
                        if (_devices.TryGetValue(id, out var d)) { d.Rgb = (span[2] & 1) != 0; d.PlayerLed = (span[2] & 2) != 0; }
                    Changed?.Invoke();
                    break;
                }
                case Msg.Edit:
                {
                    var r = new SpanReader(span);
                    string key = r.Str();
                    string json = r.Str();
                    OnEdit(key, json);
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
                    int id = info.Id;
                    if (_vigem != null) dev.Sink = new PadSink(_vigem, info, PadPrefs.Get(info), (strong, weak) => SendRumble(id, strong, weak));
                    SendSettings(dev);
                    break;
                case DeviceKind.Motion:
                case DeviceKind.Touchpad:
                    dev.Attached = SiblingPad(info) != null;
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
            Debug.WriteLine("zelytooth: " + e.Message);
        }
        lock (_lock)
        {
            _devices[info.Id] = dev;
            // Une manette arrivée après ses nœuds annexes : on les rattache.
            if (info.Kind == DeviceKind.Gamepad)
                foreach (var other in _devices.Values)
                    if ((other.Info.Kind is DeviceKind.Keys or DeviceKind.Motion or DeviceKind.Touchpad) && !other.Attached && SameDevice(other.Info, info))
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
            if (pad?.Sink is PadSink g)
            {
                if (d.Info.Kind != DeviceKind.Motion) pad.LastInput = d.LastInput; // les capteurs émettent en continu
                g.ApplyAux(d.Info, events);
            }
            return;
        }
        d.Sink?.Apply(events);
    }

    /// <summary>Change un réglage de la manette : gardé, appliqué ici et envoyé au téléphone.</summary>
    public void Update(RemoteDevice d, Action<PadSettings> change)
    {
        if (d.Sink is not PadSink pad) return;
        var s = pad.Settings.Clone();
        change(s);
        Commit(d, pad, s);
    }

    void Commit(RemoteDevice d, PadSink pad, PadSettings s)
    {
        PadPrefs.Set(d.Info, s);
        pad.SetSettings(s);
        SendSettings(d);
        CheckBattery(d);
        Changed?.Invoke();
    }

    /// <summary>Réglage changé dans l'appli du téléphone.</summary>
    void OnEdit(string key, string json)
    {
        RemoteDevice? d;
        lock (_lock) d = _devices.Values.FirstOrDefault(x => x.Info.Kind == DeviceKind.Gamepad && PadPrefs.Key(x.Info) == key);
        if (d?.Sink is not PadSink pad) return;
        try
        {
            if (System.Text.Json.Nodes.JsonNode.Parse(json) is not System.Text.Json.Nodes.JsonObject set) return;
            var s = pad.Settings.Clone();
            s.Merge(set);
            Commit(d, pad, s);
        }
        catch { }
    }

    void OnBattery(int id, int level, int state)
    {
        RemoteDevice? d;
        lock (_lock) _devices.TryGetValue(id, out d);
        if (d == null) return;
        d.Battery = level;
        d.BatteryState = state;
        CheckBattery(d);
        Changed?.Invoke();
    }

    /// <summary>Une alerte par passage sous le seuil ; réarmée en charge ou 5 points au-dessus.</summary>
    void CheckBattery(RemoteDevice d)
    {
        if (d.Sink is not PadSink pad || d.Battery < 0) return;
        int t = pad.Settings.LowBattery;
        bool charging = d.BatteryState is BatteryStatus.Charging or BatteryStatus.Full;
        if (t <= 0 || charging || d.Battery > t + 5) { d.Warned = false; return; }
        if (d.Battery > t || d.Warned) return;
        d.Warned = true;
        BatteryLow?.Invoke(d);
    }

    /// <summary>Petite vibration pour essayer l'intensité choisie.</summary>
    public void TestRumble(RemoteDevice d)
    {
        if (d.Sink is not PadSink pad) return;
        int k = pad.Settings.Rumble;
        if (k <= 0) return;
        byte v = (byte)(255 * k / 100);
        int id = d.Info.Id;
        SendRumble(id, v, v);
        ThreadPool.QueueUserWorkItem(_ => { Thread.Sleep(350); SendRumble(id, 0, 0); });
    }

    /// <summary>Réglages complets (+ modèle reconnu) vers le téléphone : lumières et appli.</summary>
    void SendSettings(RemoteDevice d)
    {
        if (d.Sink is not PadSink pad) return;
        var node = System.Text.Json.JsonSerializer.SerializeToNode(pad.Settings, PadPrefs.Json)!.AsObject();
        node["model"] = pad.Model.Label;
        node["family"] = pad.Model.Family.ToString().ToLowerInvariant();
        node["emulation"] = pad.Emulation == Emulation.DualShock4 ? "ds4" : "xbox360";
        byte[] json = System.Text.Encoding.UTF8.GetBytes(node.ToJsonString());
        if (json.Length > 1000) return;
        var m = new byte[5 + 4 + json.Length];
        m[0] = Msg.Settings;
        BitConverter.TryWriteBytes(m.AsSpan(1), 4 + json.Length);
        m[5] = (byte)d.Info.Id;
        m[6] = (byte)(d.Info.Id >> 8);
        m[7] = (byte)json.Length;
        m[8] = (byte)(json.Length >> 8);
        json.CopyTo(m, 9);
        lock (_writeLock)
        {
            try { _stream?.Write(m); } catch { }
        }
    }

    /// <summary>Vibrations demandées par le jeu → moteurs de la manette, par le téléphone.</summary>
    void SendRumble(int id, byte strong, byte weak)
    {
        lock (_writeLock)
        {
            var s = _stream;
            if (s == null) return;
            Span<byte> m = stackalloc byte[9];
            m[0] = Msg.Rumble;
            m[1] = 4;
            m[5] = (byte)id;
            m[6] = (byte)(id >> 8);
            m[7] = strong;
            m[8] = weak;
            try { s.Write(m); } catch { }
        }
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
                Adb.Run(30000, "-s", serial, "push", LocalApk, "/sdcard/Download/ZelyTooth.apk");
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
        lock (_writeLock) _stream = null;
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
