using System;
using System.Collections.Generic;
using Nefarius.ViGEm.Client;
using Nefarius.ViGEm.Client.Targets;
using Nefarius.ViGEm.Client.Targets.Xbox360;

namespace Relais;

/// <summary>Interface commune : reçoit un paquet d'événements evdev (un EV_SYN) et l'applique sur le PC.</summary>
interface ISink : IDisposable
{
    void Apply(ReadOnlySpan<InputEvent> events);
}

/// <summary>
/// Manette Bluetooth du téléphone → manette Xbox 360 virtuelle (ViGEmBus), donc XInput pour tous les jeux.
/// Gère les dispositions evdev courantes : Xbox (hid-generic / hid-microsoft), PlayStation, Switch, 8BitDo.
/// </summary>
sealed class GamepadSink : ISink
{
    // Codes evdev
    const int BTN_SOUTH = 304, BTN_EAST = 305, BTN_NORTH = 307, BTN_WEST = 308, BTN_TL = 310, BTN_TR = 311,
        BTN_TL2 = 312, BTN_TR2 = 313, BTN_SELECT = 314, BTN_START = 315, BTN_MODE = 316, BTN_THUMBL = 317, BTN_THUMBR = 318,
        BTN_DPAD_UP = 544, BTN_DPAD_DOWN = 545, BTN_DPAD_LEFT = 546, BTN_DPAD_RIGHT = 547,
        KEY_BACK = 158, KEY_MENU = 139, KEY_HOMEPAGE = 172;
    const int ABS_X = 0, ABS_Y = 1, ABS_Z = 2, ABS_RX = 3, ABS_RY = 4, ABS_RZ = 5, ABS_GAS = 9, ABS_BRAKE = 10, ABS_HAT0X = 16, ABS_HAT0Y = 17;

    enum Role { None, LX, LY, RX, RY, LT, RT, HatX, HatY }

    readonly IXbox360Controller _pad;
    readonly Dictionary<int, Xbox360Button> _buttons = new();
    readonly Dictionary<int, (Role Role, int Min, int Max)> _axes = new();
    bool _hasAnalogLT, _hasAnalogRT;
    bool _dpadUp, _dpadDown, _dpadLeft, _dpadRight; // venant des boutons
    int _hatX, _hatY;                                 // venant du chapeau

    public GamepadSink(ViGEmClient client, DeviceInfo info)
    {
        BuildMap(info);
        _pad = client.CreateXbox360Controller();
        _pad.AutoSubmitReport = false;
        _pad.Connect();
    }

    void BuildMap(DeviceInfo info)
    {
        // Xbox et 8BitDo (mode Xbox / Android) : 307 = X, 308 = Y. PlayStation / Switch (positionnel) : 307 = nord, 308 = ouest.
        bool xboxLayout = info.Vendor is 0x045e or 0x2dc8;
        _buttons[BTN_SOUTH] = Xbox360Button.A;
        _buttons[BTN_EAST] = Xbox360Button.B;
        _buttons[BTN_NORTH] = xboxLayout ? Xbox360Button.X : Xbox360Button.Y;
        _buttons[BTN_WEST] = xboxLayout ? Xbox360Button.Y : Xbox360Button.X;
        _buttons[BTN_TL] = Xbox360Button.LeftShoulder;
        _buttons[BTN_TR] = Xbox360Button.RightShoulder;
        _buttons[BTN_SELECT] = Xbox360Button.Back;
        _buttons[KEY_BACK] = Xbox360Button.Back;
        _buttons[BTN_START] = Xbox360Button.Start;
        _buttons[KEY_MENU] = Xbox360Button.Start;
        _buttons[BTN_MODE] = Xbox360Button.Guide;
        _buttons[KEY_HOMEPAGE] = Xbox360Button.Guide;
        _buttons[BTN_THUMBL] = Xbox360Button.LeftThumb;
        _buttons[BTN_THUMBR] = Xbox360Button.RightThumb;

        void Axis(int code, Role role)
        {
            if (info.Abs.TryGetValue(code, out var r) && r.Max > r.Min) _axes[code] = (role, r.Min, r.Max);
        }
        Axis(ABS_X, Role.LX);
        Axis(ABS_Y, Role.LY);
        bool hasRx = info.Abs.ContainsKey(ABS_RX);
        bool hasPedals = info.Abs.ContainsKey(ABS_GAS) || info.Abs.ContainsKey(ABS_BRAKE);
        if (hasRx)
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
            if (a.Role == Role.LT) _hasAnalogLT = true;
            if (a.Role == Role.RT) _hasAnalogRT = true;
        }
    }

    /// <summary>Touches d'un nœud annexe (« Consumer Control » de la manette Xbox : Vue, Xbox, Partage).</summary>
    public bool Handles(int code) => _buttons.ContainsKey(code);

    public void Apply(ReadOnlySpan<InputEvent> events)
    {
        bool dirty = false;
        foreach (var e in events)
        {
            if (e.Type == 1)
            {
                bool down = e.Value != 0;
                if (_buttons.TryGetValue(e.Code, out var btn)) { _pad.SetButtonState(btn, down); dirty = true; }
                else switch (e.Code)
                {
                    case BTN_DPAD_UP: _dpadUp = down; dirty = true; break;
                    case BTN_DPAD_DOWN: _dpadDown = down; dirty = true; break;
                    case BTN_DPAD_LEFT: _dpadLeft = down; dirty = true; break;
                    case BTN_DPAD_RIGHT: _dpadRight = down; dirty = true; break;
                    case BTN_TL2 when !_hasAnalogLT: _pad.SetSliderValue(Xbox360Slider.LeftTrigger, down ? (byte)255 : (byte)0); dirty = true; break;
                    case BTN_TR2 when !_hasAnalogRT: _pad.SetSliderValue(Xbox360Slider.RightTrigger, down ? (byte)255 : (byte)0); dirty = true; break;
                }
            }
            else if (e.Type == 3 && _axes.TryGetValue(e.Code, out var ax))
            {
                dirty = true;
                switch (ax.Role)
                {
                    case Role.LX: _pad.SetAxisValue(Xbox360Axis.LeftThumbX, Stick(e.Value, ax.Min, ax.Max, false)); break;
                    case Role.LY: _pad.SetAxisValue(Xbox360Axis.LeftThumbY, Stick(e.Value, ax.Min, ax.Max, true)); break;
                    case Role.RX: _pad.SetAxisValue(Xbox360Axis.RightThumbX, Stick(e.Value, ax.Min, ax.Max, false)); break;
                    case Role.RY: _pad.SetAxisValue(Xbox360Axis.RightThumbY, Stick(e.Value, ax.Min, ax.Max, true)); break;
                    case Role.LT: _pad.SetSliderValue(Xbox360Slider.LeftTrigger, Trigger(e.Value, ax.Min, ax.Max)); break;
                    case Role.RT: _pad.SetSliderValue(Xbox360Slider.RightTrigger, Trigger(e.Value, ax.Min, ax.Max)); break;
                    case Role.HatX: _hatX = Math.Sign(e.Value - (ax.Min + ax.Max) / 2); break;
                    case Role.HatY: _hatY = Math.Sign(e.Value - (ax.Min + ax.Max) / 2); break;
                }
            }
        }
        if (!dirty) return;
        _pad.SetButtonState(Xbox360Button.Up, _dpadUp || _hatY < 0);
        _pad.SetButtonState(Xbox360Button.Down, _dpadDown || _hatY > 0);
        _pad.SetButtonState(Xbox360Button.Left, _dpadLeft || _hatX < 0);
        _pad.SetButtonState(Xbox360Button.Right, _dpadRight || _hatX > 0);
        _pad.SubmitReport();
    }

    static short Stick(int v, int min, int max, bool invert)
    {
        double center = (min + (double)max) / 2.0, half = (max - (double)min) / 2.0;
        double t = Math.Clamp((v - center) / half, -1.0, 1.0);
        if (invert) t = -t;
        return (short)Math.Round(t * 32767.0);
    }

    static byte Trigger(int v, int min, int max)
    {
        double t = Math.Clamp((v - (double)min) / (max - (double)min), 0.0, 1.0);
        return (byte)Math.Round(t * 255.0);
    }

    public void Dispose()
    {
        try { _pad.Disconnect(); } catch { }
    }
}
