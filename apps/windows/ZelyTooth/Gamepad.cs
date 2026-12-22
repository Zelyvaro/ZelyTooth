using System;
using System.Collections.Generic;
using System.Diagnostics;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace ZelyTooth;

/// <summary>Interface commune : reçoit un paquet d'événements evdev (un EV_SYN) et l'applique sur le PC.</summary>
interface ISink : IDisposable
{
    void Apply(ReadOnlySpan<InputEvent> events);
}

enum PadFamily { Xbox, PlayStation, Nintendo, Other }

/// <summary>Manette virtuelle vue par le PC. ViGEmBus n'imite que ces deux modèles (pilotes Windows natifs).</summary>
enum Emulation { Xbox360, DualShock4 }

sealed record PadModel(string Label, PadFamily Family)
{
    public Emulation Default => Family == PadFamily.PlayStation ? Emulation.DualShock4 : Emulation.Xbox360;

    /// <summary>Modèle exact d'après le fabricant / produit USB-IF (identiques en Bluetooth).</summary>
    public static PadModel Detect(DeviceInfo i)
    {
        int p = i.Product;
        switch (i.Vendor)
        {
            case 0x045e:
                return p switch
                {
                    0x0b12 or 0x0b13 => new("Xbox Series X|S", PadFamily.Xbox),
                    0x02e3 => new("Xbox Elite", PadFamily.Xbox),
                    0x0b00 or 0x0b02 or 0x0b05 or 0x0b22 => new("Xbox Elite Series 2", PadFamily.Xbox),
                    0x0b0a or 0x0b0c => new("Xbox Adaptive", PadFamily.Xbox),
                    0x028e or 0x028f or 0x0291 or 0x02a1 or 0x0719 => new("Xbox 360", PadFamily.Xbox),
                    _ => new("Xbox One", PadFamily.Xbox),
                };
            case 0x054c:
                return p switch
                {
                    0x0ce6 => new("DualSense", PadFamily.PlayStation),
                    0x0df2 => new("DualSense Edge", PadFamily.PlayStation),
                    0x05c4 or 0x09cc or 0x0ba0 => new("DualShock 4", PadFamily.PlayStation),
                    0x0268 => new("DualShock 3", PadFamily.PlayStation),
                    _ => new("PlayStation", PadFamily.PlayStation),
                };
            case 0x057e:
                return p switch
                {
                    0x2009 => new("Switch Pro", PadFamily.Nintendo),
                    0x2006 => new("Joy-Con (G)", PadFamily.Nintendo),
                    0x2007 => new("Joy-Con (D)", PadFamily.Nintendo),
                    0x200e => new("Joy-Con", PadFamily.Nintendo),
                    0x2017 => new("Manette SNES", PadFamily.Nintendo),
                    _ => new("Nintendo", PadFamily.Nintendo),
                };
            case 0x18d1 when p == 0x9400: return new("Stadia", PadFamily.Other);
            case 0x28de: return new("Steam Controller", PadFamily.Other);
            case 0x1949: return new("Luna", PadFamily.Other);
        }
        string n = i.Name;
        if (n.Contains("Xbox", StringComparison.OrdinalIgnoreCase)) return new("Xbox", PadFamily.Xbox);
        if (n.Contains("DualSense", StringComparison.OrdinalIgnoreCase)) return new("DualSense", PadFamily.PlayStation);
        return new(n.Length > 0 ? n : "Manette", PadFamily.Other);
    }
}

[Flags]
enum Btn : uint
{
    None = 0, South = 1, East = 2, North = 4, West = 8, LB = 16, RB = 32, Back = 64, Start = 128, Guide = 256,
    LS = 512, RS = 1024, Share = 2048, TouchClick = 4096, Up = 8192, Down = 16384, Left = 32768, Right = 65536,
    L2 = 131072, R2 = 262144,
}

/// <summary>État normalisé d'une manette, indépendant du modèle d'origine et de la manette imitée.</summary>
struct PadState
{
    public Btn Buttons;
    public float LX, LY, RX, RY; // -1..1, Y positif = haut
    public float LT, RT;         // 0..1
    public int HatX, HatY;
    public bool HasMotion;
    public short GyroX, GyroY, GyroZ, AccelX, AccelY, AccelZ; // unités DualShock 4
    public uint MotionTime;                                     // µs (MSC_TIMESTAMP)
    public Touch T0, T1;

    public bool Has(Btn b) => (Buttons & b) != 0;
    public void Set(Btn b, bool on) { if (on) Buttons |= b; else Buttons &= ~b; }
}

struct Touch { public bool Down; public byte Id; public int X, Y; }

interface IPadOutput : IDisposable
{
    void Submit(in PadState s);
}

/// <summary>
/// Manette Bluetooth du téléphone → manette virtuelle (Xbox 360 ou DualShock 4). Reçoit aussi les nœuds annexes
/// de la même manette : touches « Consumer Control », capteurs de mouvement et pavé tactile.
/// </summary>
sealed class PadSink : ISink
{
    // Codes evdev
    const int BTN_LEFT = 272, BTN_SOUTH = 304, BTN_EAST = 305, BTN_NORTH = 307, BTN_WEST = 308, BTN_Z = 309, BTN_TL = 310,
        BTN_TR = 311, BTN_TL2 = 312, BTN_TR2 = 313, BTN_SELECT = 314, BTN_START = 315, BTN_MODE = 316, BTN_THUMBL = 317,
        BTN_THUMBR = 318, BTN_DPAD_UP = 544, BTN_DPAD_DOWN = 545, BTN_DPAD_LEFT = 546, BTN_DPAD_RIGHT = 547,
        KEY_BACK = 158, KEY_MENU = 139, KEY_HOMEPAGE = 172, KEY_RECORD = 167;
    const int ABS_X = 0, ABS_Y = 1, ABS_Z = 2, ABS_RX = 3, ABS_RY = 4, ABS_RZ = 5, ABS_GAS = 9, ABS_BRAKE = 10,
        ABS_HAT0X = 16, ABS_HAT0Y = 17, ABS_MT_SLOT = 47, ABS_MT_POSITION_X = 53, ABS_MT_POSITION_Y = 54, ABS_MT_TRACKING_ID = 57;

    enum Role { None, LX, LY, RX, RY, LT, RT, HatX, HatY }

    public readonly PadModel Model;
    public Emulation Emulation { get; private set; }

    readonly ViGEmClient _client;
    readonly Action<byte, byte> _rumble;
    readonly Dictionary<int, Btn> _buttons = new();
    readonly Dictionary<int, (Role Role, int Min, int Max)> _axes = new();
    readonly bool _analogLT, _analogRT;
    readonly object _lock = new();
    IPadOutput _out;
    PadState _s;
    Btn _dpadButtons;
    int _slot;
    byte _nextTouchId;

    public PadSettings Settings { get; private set; }

    public PadSink(ViGEmClient client, DeviceInfo info, PadSettings settings, Action<byte, byte> rumble)
    {
        _client = client;
        _rumble = rumble;
        Model = PadModel.Detect(info);
        Settings = settings;
        Emulation = settings.EmulationFor(Model);

        // Xbox en Bluetooth (hid-generic / hid-microsoft) et 8BitDo : 307 = X (ouest), 308 = Y (nord).
        // PlayStation, Switch et le reste (convention Linux, positionnelle) : 307 = nord, 308 = ouest.
        bool xboxLayout = info.Vendor is 0x045e or 0x2dc8;
        _buttons[BTN_SOUTH] = Btn.South;
        _buttons[BTN_EAST] = Btn.East;
        _buttons[BTN_NORTH] = xboxLayout ? Btn.West : Btn.North;
        _buttons[BTN_WEST] = xboxLayout ? Btn.North : Btn.West;
        _buttons[BTN_TL] = Btn.LB;
        _buttons[BTN_TR] = Btn.RB;
        _buttons[BTN_SELECT] = Btn.Back;
        _buttons[KEY_BACK] = Btn.Back;
        _buttons[BTN_START] = Btn.Start;
        _buttons[KEY_MENU] = Btn.Start;
        _buttons[BTN_MODE] = Btn.Guide;
        _buttons[KEY_HOMEPAGE] = Btn.Guide;
        _buttons[BTN_THUMBL] = Btn.LS;
        _buttons[BTN_THUMBR] = Btn.RS;
        _buttons[KEY_RECORD] = Btn.Share;                         // Partage des manettes Xbox Series
        if (Model.Family == PadFamily.Nintendo) _buttons[BTN_Z] = Btn.Share; // Capture

        void Axis(int code, Role role)
        {
            if (info.Abs.TryGetValue(code, out var r) && r.Max > r.Min) _axes[code] = (role, r.Min, r.Max);
        }
        Axis(ABS_X, Role.LX);
        Axis(ABS_Y, Role.LY);
        bool hasPedals = info.Abs.ContainsKey(ABS_GAS) || info.Abs.ContainsKey(ABS_BRAKE);
        if (info.Abs.ContainsKey(ABS_RX))
        {
            // Disposition « xpad » / PlayStation : stick droit = RX/RY, gâchettes = Z/RZ (sauf si GAS/BRAKE existent).
            Axis(ABS_RX, Role.RX);
            Axis(ABS_RY, Role.RY);
            if (hasPedals) { Axis(ABS_BRAKE, Role.LT); Axis(ABS_GAS, Role.RT); }
            else { Axis(ABS_Z, Role.LT); Axis(ABS_RZ, Role.RT); }
        }
        else
        {
            // Disposition HID Xbox Bluetooth : stick droit = Z/RZ, gâchettes = BRAKE/GAS.
            Axis(ABS_Z, Role.RX);
            Axis(ABS_RZ, Role.RY);
            Axis(ABS_BRAKE, Role.LT);
            Axis(ABS_GAS, Role.RT);
        }
        Axis(ABS_HAT0X, Role.HatX);
        Axis(ABS_HAT0Y, Role.HatY);
        foreach (var a in _axes.Values)
        {
            if (a.Role == Role.LT) _analogLT = true;
            if (a.Role == Role.RT) _analogRT = true;
        }
        _out = CreateOutput(Emulation);
    }

    IPadOutput CreateOutput(Emulation e) => e == Emulation.DualShock4
        ? new DualShockOutput(_client, Rumble)
        : new XboxOutput(_client, Rumble);

    /// <summary>Vibrations du jeu, à l'intensité choisie.</summary>
    void Rumble(byte strong, byte weak)
    {
        int k = Settings.Rumble;
        _rumble((byte)(strong * k / 100), (byte)(weak * k / 100));
    }

    /// <summary>Nouveaux réglages. Changer de manette imitée la débranche puis la rebranche.</summary>
    public void SetSettings(PadSettings s)
    {
        lock (_lock)
        {
            Settings = s;
            var e = s.EmulationFor(Model);
            if (e != Emulation)
            {
                _out.Dispose();
                _rumble(0, 0);
                Emulation = e;
                _out = CreateOutput(e);
            }
            Flush();
        }
    }

    /// <summary>Touches d'un nœud annexe (« Consumer Control » de certaines manettes : Vue, Xbox, Partage).</summary>
    public bool Handles(int code) => _buttons.ContainsKey(code);

    public void Apply(ReadOnlySpan<InputEvent> events)
    {
        lock (_lock)
        {
            foreach (var e in events) ApplyPad(e);
            Flush();
        }
    }

    /// <summary>Nœud annexe de la même manette.</summary>
    public void ApplyAux(DeviceInfo aux, ReadOnlySpan<InputEvent> events)
    {
        lock (_lock)
        {
            switch (aux.Kind)
            {
                case DeviceKind.Motion:
                    foreach (var e in events) ApplyMotion(aux, e);
                    _s.HasMotion = true;
                    break;
                case DeviceKind.Touchpad:
                    foreach (var e in events) ApplyTouch(aux, e);
                    break;
                default:
                    foreach (var e in events) if (e.Type == 1 && Handles(e.Code)) ApplyPad(e);
                    break;
            }
            Flush();
        }
    }

    void ApplyPad(in InputEvent e)
    {
        if (e.Type == 1)
        {
            bool down = e.Value != 0;
            if (_buttons.TryGetValue(e.Code, out var b)) { _s.Set(b, down); return; }
            switch (e.Code)
            {
                case BTN_DPAD_UP: Dpad(Btn.Up, down); break;
                case BTN_DPAD_DOWN: Dpad(Btn.Down, down); break;
                case BTN_DPAD_LEFT: Dpad(Btn.Left, down); break;
                case BTN_DPAD_RIGHT: Dpad(Btn.Right, down); break;
                case BTN_TL2: _s.Set(Btn.L2, down); if (!_analogLT) _s.LT = down ? 1 : 0; break;
                case BTN_TR2: _s.Set(Btn.R2, down); if (!_analogRT) _s.RT = down ? 1 : 0; break;
            }
        }
        else if (e.Type == 3 && _axes.TryGetValue(e.Code, out var ax))
        {
            switch (ax.Role)
            {
                case Role.LX: _s.LX = Stick(e.Value, ax.Min, ax.Max); break;
                case Role.LY: _s.LY = -Stick(e.Value, ax.Min, ax.Max); break;
                case Role.RX: _s.RX = Stick(e.Value, ax.Min, ax.Max); break;
                case Role.RY: _s.RY = -Stick(e.Value, ax.Min, ax.Max); break;
                case Role.LT: _s.LT = Trigger(e.Value, ax.Min, ax.Max); break;
                case Role.RT: _s.RT = Trigger(e.Value, ax.Min, ax.Max); break;
                case Role.HatX: _s.HatX = Math.Sign(e.Value - (ax.Min + ax.Max) / 2); break;
                case Role.HatY: _s.HatY = Math.Sign(e.Value - (ax.Min + ax.Max) / 2); break;
            }
        }
    }

    void Dpad(Btn b, bool down)
    {
        if (down) _dpadButtons |= b; else _dpadButtons &= ~b;
    }

    /// <summary>Capteurs (hid-playstation, hid-nintendo) : accéléro ABS_X/Y/Z, gyro ABS_RX/RY/RZ, résolution donnée par le noyau.</summary>
    void ApplyMotion(DeviceInfo aux, in InputEvent e)
    {
        if (e.Type == 4 && e.Code == 5) { _s.MotionTime = unchecked((uint)e.Value); return; }
        if (e.Type != 3 || e.Code > ABS_RZ) return;
        int res = aux.Abs.TryGetValue(e.Code, out var a) ? a.Res : 0;
        bool gyro = e.Code >= ABS_RX;
        // DualShock 4 : 8192 par g, ~16 par °/s.
        double v = res > 0 ? e.Value * (gyro ? 16.0 : 8192.0) / res : e.Value;
        short s = (short)Math.Clamp(Math.Round(v), short.MinValue, short.MaxValue);
        switch (e.Code)
        {
            case ABS_X: _s.AccelX = s; break;
            case ABS_Y: _s.AccelY = s; break;
            case ABS_Z: _s.AccelZ = s; break;
            case ABS_RX: _s.GyroX = s; break;
            case ABS_RY: _s.GyroY = s; break;
            case ABS_RZ: _s.GyroZ = s; break;
        }
    }

    /// <summary>Pavé tactile multipoint (protocole B) ramené à la surface du DualShock 4 (1920 × 943).</summary>
    void ApplyTouch(DeviceInfo aux, in InputEvent e)
    {
        if (e.Type == 1 && e.Code == BTN_LEFT) { _s.Set(Btn.TouchClick, e.Value != 0); return; }
        if (e.Type != 3) return;
        if (e.Code == ABS_MT_SLOT) { _slot = e.Value; return; }
        if (_slot is < 0 or > 1) return;
        ref Touch t = ref (_slot == 0 ? ref _s.T0 : ref _s.T1);
        switch (e.Code)
        {
            case ABS_MT_TRACKING_ID:
                if (e.Value < 0) t.Down = false;
                else { t.Down = true; t.Id = (byte)(_nextTouchId++ & 0x7f); }
                break;
            case ABS_MT_POSITION_X:
                t.X = Scale(aux, e.Code, e.Value, 1919);
                break;
            case ABS_MT_POSITION_Y:
                t.Y = Scale(aux, e.Code, e.Value, 942);
                break;
        }
    }

    static int Scale(DeviceInfo aux, int code, int v, int to)
    {
        if (!aux.Abs.TryGetValue(code, out var a) || a.Max <= a.Min) return Math.Clamp(v, 0, to);
        return (int)Math.Clamp(Math.Round((v - a.Min) * (double)to / (a.Max - a.Min)), 0, to);
    }

    void Flush()
    {
        _s.Set(Btn.Up, _dpadButtons.HasFlag(Btn.Up) || _s.HatY < 0);
        _s.Set(Btn.Down, _dpadButtons.HasFlag(Btn.Down) || _s.HatY > 0);
        _s.Set(Btn.Left, _dpadButtons.HasFlag(Btn.Left) || _s.HatX < 0);
        _s.Set(Btn.Right, _dpadButtons.HasFlag(Btn.Right) || _s.HatX > 0);
        if (_analogLT) _s.Set(Btn.L2, _s.LT > 0.04f);
        if (_analogRT) _s.Set(Btn.R2, _s.RT > 0.04f);

        var o = _s;
        DeadZone(ref o.LX, ref o.LY, Settings.DeadzoneL / 100f);
        DeadZone(ref o.RX, ref o.RY, Settings.DeadzoneR / 100f);
        if (Settings.Swap)
        {
            var b = o.Buttons & ~(Btn.South | Btn.East | Btn.West | Btn.North);
            if (o.Has(Btn.South)) b |= Btn.East;
            if (o.Has(Btn.East)) b |= Btn.South;
            if (o.Has(Btn.West)) b |= Btn.North;
            if (o.Has(Btn.North)) b |= Btn.West;
            o.Buttons = b;
        }
        _out.Submit(o);
    }

    /// <summary>Zone morte radiale, puis remise à l'échelle : pas de saut en sortie de zone.</summary>
    static void DeadZone(ref float x, ref float y, float dz)
    {
        if (dz <= 0) return;
        float m = MathF.Sqrt(x * x + y * y);
        if (m <= dz) { x = 0; y = 0; return; }
        float k = MathF.Min(1f, (m - dz) / (1f - dz)) / m;
        x *= k;
        y *= k;
    }

    static float Stick(int v, int min, int max)
    {
        double center = (min + (double)max) / 2.0, half = (max - (double)min) / 2.0;
        return (float)Math.Clamp((v - center) / half, -1.0, 1.0);
    }

    static float Trigger(int v, int min, int max) => (float)Math.Clamp((v - (double)min) / (max - (double)min), 0.0, 1.0);

    public void Dispose()
    {
        lock (_lock) _out.Dispose();
    }
}

/// <summary>Manette Xbox 360 (XInput) : reconnue par tous les jeux, bouton Xbox compris.</summary>
sealed class XboxOutput : IPadOutput
{
    readonly IXbox360Controller _pad;
    bool _share;

    public XboxOutput(ViGEmClient client, Action<byte, byte> rumble)
    {
        _pad = client.CreateXbox360Controller();
        _pad.AutoSubmitReport = false;
        _pad.FeedbackReceived += (_, e) => rumble(e.LargeMotor, e.SmallMotor);
        _pad.Connect();
    }

    public void Submit(in PadState s)
    {
        _pad.SetButtonState(Xbox360Button.A, s.Has(Btn.South));
        _pad.SetButtonState(Xbox360Button.B, s.Has(Btn.East));
        _pad.SetButtonState(Xbox360Button.X, s.Has(Btn.West));
        _pad.SetButtonState(Xbox360Button.Y, s.Has(Btn.North));
        _pad.SetButtonState(Xbox360Button.LeftShoulder, s.Has(Btn.LB));
        _pad.SetButtonState(Xbox360Button.RightShoulder, s.Has(Btn.RB));
        _pad.SetButtonState(Xbox360Button.Back, s.Has(Btn.Back) || s.Has(Btn.TouchClick));
        _pad.SetButtonState(Xbox360Button.Start, s.Has(Btn.Start));
        _pad.SetButtonState(Xbox360Button.Guide, s.Has(Btn.Guide));
        _pad.SetButtonState(Xbox360Button.LeftThumb, s.Has(Btn.LS));
        _pad.SetButtonState(Xbox360Button.RightThumb, s.Has(Btn.RS));
        _pad.SetButtonState(Xbox360Button.Up, s.Has(Btn.Up));
        _pad.SetButtonState(Xbox360Button.Down, s.Has(Btn.Down));
        _pad.SetButtonState(Xbox360Button.Left, s.Has(Btn.Left));
        _pad.SetButtonState(Xbox360Button.Right, s.Has(Btn.Right));
        _pad.SetAxisValue(Xbox360Axis.LeftThumbX, Axis(s.LX));
        _pad.SetAxisValue(Xbox360Axis.LeftThumbY, Axis(s.LY));
        _pad.SetAxisValue(Xbox360Axis.RightThumbX, Axis(s.RX));
        _pad.SetAxisValue(Xbox360Axis.RightThumbY, Axis(s.RY));
        _pad.SetSliderValue(Xbox360Slider.LeftTrigger, (byte)Math.Round(s.LT * 255));
        _pad.SetSliderValue(Xbox360Slider.RightTrigger, (byte)Math.Round(s.RT * 255));
        _pad.SubmitReport();

        // Pas de bouton Partage en Xbox 360 : il fait comme sur PC, une capture de la Xbox Game Bar (Win+Alt+Impr).
        bool share = s.Has(Btn.Share);
        if (share && !_share) Capture();
        _share = share;
    }

    static short Axis(float v) => (short)Math.Round(Math.Clamp(v, -1f, 1f) * 32767f);

    static void Capture()
    {
        const ushort VK_LWIN = 0x5B, VK_MENU = 0x12, VK_SNAPSHOT = 0x2C;
        static Native.INPUT K(ushort vk, bool up) => new()
        {
            type = Native.INPUT_KEYBOARD,
            u = new Native.InputUnion { ki = new Native.KEYBDINPUT { wVk = vk, dwFlags = up ? Native.KEYEVENTF_KEYUP : 0 } },
        };
        Native.Send(new List<Native.INPUT>
        {
            K(VK_LWIN, false), K(VK_MENU, false), K(VK_SNAPSHOT, false),
            K(VK_SNAPSHOT, true), K(VK_MENU, true), K(VK_LWIN, true),
        });
    }

    public void Dispose()
    {
        try { _pad.Disconnect(); } catch { }
    }
}

/// <summary>
/// Manette DualShock 4 : bouton PS, Share, clic et doigts du pavé tactile, gyroscope et accéléromètre.
/// Rapport complet (DS4_REPORT_EX, 63 octets) pour transmettre tout ce que l'API simplifiée de ViGEm ne couvre pas.
/// </summary>
sealed class DualShockOutput : IPadOutput
{
    readonly IDualShock4Controller _pad;
    readonly byte[] _r = new byte[63];
    readonly Stopwatch _clock = Stopwatch.StartNew();
    byte _counter, _touchPacket;

    public DualShockOutput(ViGEmClient client, Action<byte, byte> rumble)
    {
        _pad = client.CreateDualShock4Controller();
        _pad.AutoSubmitReport = false;
        _pad.Connect();
        new System.Threading.Thread(() => Feedback(rumble)) { IsBackground = true, Name = "zelytooth-ds4-feedback" }.Start();
    }

    volatile bool _closed;

    /// <summary>Rapport de sortie du jeu (USB 0x05) : [1] drapeaux, [4] moteur faible, [5] moteur fort.</summary>
    void Feedback(Action<byte, byte> rumble)
    {
        byte strong = 0, weak = 0;
        while (!_closed)
        {
            try
            {
                var buf = System.Linq.Enumerable.ToArray(_pad.AwaitRawOutputReport(250, out bool timedOut));
                if (timedOut || buf.Length < 6 || buf[0] != 0x05 || (buf[1] & 0x01) == 0) continue;
                if (buf[5] == strong && buf[4] == weak) continue;
                strong = buf[5];
                weak = buf[4];
                rumble(strong, weak);
            }
            catch
            {
                if (_closed) return;
                System.Threading.Thread.Sleep(250);
            }
        }
    }

    public void Submit(in PadState s)
    {
        var r = _r;
        r[0] = Stick(s.LX);
        r[1] = Stick(-s.LY);
        r[2] = Stick(s.RX);
        r[3] = Stick(-s.RY);

        int hat = (s.Has(Btn.Up), s.Has(Btn.Down), s.Has(Btn.Left), s.Has(Btn.Right)) switch
        {
            (true, false, false, false) => 0,
            (true, false, false, true) => 1,
            (false, false, false, true) => 2,
            (false, true, false, true) => 3,
            (false, true, false, false) => 4,
            (false, true, true, false) => 5,
            (false, false, true, false) => 6,
            (true, false, true, false) => 7,
            _ => 8,
        };
        int b = hat;
        if (s.Has(Btn.West)) b |= 1 << 4;   // carré
        if (s.Has(Btn.South)) b |= 1 << 5;  // croix
        if (s.Has(Btn.East)) b |= 1 << 6;   // rond
        if (s.Has(Btn.North)) b |= 1 << 7;  // triangle
        if (s.Has(Btn.LB)) b |= 1 << 8;
        if (s.Has(Btn.RB)) b |= 1 << 9;
        if (s.Has(Btn.L2)) b |= 1 << 10;
        if (s.Has(Btn.R2)) b |= 1 << 11;
        if (s.Has(Btn.Back)) b |= 1 << 12;  // Share / Create (Vue sur Xbox)
        if (s.Has(Btn.Start)) b |= 1 << 13; // Options
        if (s.Has(Btn.LS)) b |= 1 << 14;
        if (s.Has(Btn.RS)) b |= 1 << 15;
        r[4] = (byte)b;
        r[5] = (byte)(b >> 8);
        int special = (s.Has(Btn.Guide) ? 1 : 0) | (s.Has(Btn.TouchClick) || s.Has(Btn.Share) ? 2 : 0);
        r[6] = (byte)(special | (_counter++ << 2));
        r[7] = (byte)Math.Round(s.LT * 255);
        r[8] = (byte)Math.Round(s.RT * 255);

        // Horodatage en unités de 16/3 µs, celui des capteurs s'il existe (les jeux intègrent le gyro avec).
        ulong us = s.HasMotion ? s.MotionTime : (ulong)(_clock.ElapsedTicks * 1_000_000 / Stopwatch.Frequency);
        ushort ts = (ushort)(us * 3 / 16);
        r[9] = (byte)ts;
        r[10] = (byte)(ts >> 8);
        r[11] = 0;

        short ax = s.AccelX, ay = s.AccelY, az = s.AccelZ;
        if (!s.HasMotion) { ax = 0; ay = 8192; az = 0; } // posée à plat
        Put16(12, s.GyroX); Put16(14, s.GyroY); Put16(16, s.GyroZ);
        Put16(18, ax); Put16(20, ay); Put16(22, az);
        r[29] = 0x1B; // branchée, batterie pleine

        r[32] = 1;
        r[33] = _touchPacket++;
        Finger(34, s.T0);
        Finger(38, s.T1);
        for (int o = 42; o < 60; o += 9) { r[o + 1] = 0x80; r[o + 5] = 0x80; }

        _pad.SubmitRawReport(r);
    }

    void Finger(int o, in Touch t)
    {
        _r[o] = (byte)((t.Down ? 0 : 0x80) | (t.Id & 0x7f));
        _r[o + 1] = (byte)t.X;
        _r[o + 2] = (byte)(((t.X >> 8) & 0x0f) | ((t.Y & 0x0f) << 4));
        _r[o + 3] = (byte)(t.Y >> 4);
    }

    void Put16(int o, short v)
    {
        _r[o] = (byte)v;
        _r[o + 1] = (byte)(v >> 8);
    }

    static byte Stick(float v) => (byte)Math.Clamp(Math.Round((v + 1f) * 127.5f), 0, 255);

    public void Dispose()
    {
        _closed = true;
        try { _pad.Disconnect(); } catch { }
    }
}
