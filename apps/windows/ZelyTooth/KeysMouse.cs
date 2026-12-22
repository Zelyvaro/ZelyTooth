using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace ZelyTooth;

/// <summary>Injection Windows (SendInput) : codes de balayage pour le clavier, déplacements relatifs pour la souris.</summary>
static class Native
{
    [StructLayout(LayoutKind.Sequential)]
    public struct INPUT { public uint type; public InputUnion u; }

    [StructLayout(LayoutKind.Explicit)]
    public struct InputUnion
    {
        [FieldOffset(0)] public MOUSEINPUT mi;
        [FieldOffset(0)] public KEYBDINPUT ki;
    }

    [StructLayout(LayoutKind.Sequential)]
    public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr dwExtraInfo; }

    [StructLayout(LayoutKind.Sequential)]
    public struct KEYBDINPUT { public ushort wVk, wScan; public uint dwFlags, time; public IntPtr dwExtraInfo; }

    public const uint INPUT_MOUSE = 0, INPUT_KEYBOARD = 1;
    public const uint KEYEVENTF_EXTENDEDKEY = 0x1, KEYEVENTF_KEYUP = 0x2, KEYEVENTF_SCANCODE = 0x8;
    public const uint MOUSEEVENTF_MOVE = 0x1, MOUSEEVENTF_LEFTDOWN = 0x2, MOUSEEVENTF_LEFTUP = 0x4, MOUSEEVENTF_RIGHTDOWN = 0x8,
        MOUSEEVENTF_RIGHTUP = 0x10, MOUSEEVENTF_MIDDLEDOWN = 0x20, MOUSEEVENTF_MIDDLEUP = 0x40, MOUSEEVENTF_XDOWN = 0x80,
        MOUSEEVENTF_XUP = 0x100, MOUSEEVENTF_WHEEL = 0x800, MOUSEEVENTF_HWHEEL = 0x1000;

    [DllImport("user32.dll", SetLastError = true)]
    public static extern uint SendInput(uint n, INPUT[] inputs, int size);

    public static readonly int Size = Marshal.SizeOf<INPUT>();

    public static void Send(List<INPUT> list)
    {
        if (list.Count == 0) return;
        SendInput((uint)list.Count, list.ToArray(), Size);
    }
}

/// <summary>Clavier Bluetooth (ou touches multimédia) → clavier Windows.</summary>
sealed class KeyboardSink : ISink
{
    readonly HashSet<int> _held = new();
    readonly List<Native.INPUT> _batch = new(16);

    /// <summary>Codes Linux KEY_* → (code de balayage set 1, étendu E0). 1 à 88 sont identiques au set 1.</summary>
    static readonly Dictionary<int, (ushort Scan, bool Ext)> Extended = new()
    {
        [96] = (0x1C, true),  // pavé Entrée
        [97] = (0x1D, true),  // Ctrl droit
        [98] = (0x35, true),  // pavé /
        [99] = (0x37, true),  // Impr. écran
        [100] = (0x38, true), // Alt Gr
        [102] = (0x47, true), [103] = (0x48, true), [104] = (0x49, true), [105] = (0x4B, true),
        [106] = (0x4D, true), [107] = (0x4F, true), [108] = (0x50, true), [109] = (0x51, true),
        [110] = (0x52, true), [111] = (0x53, true),
        [113] = (0x20, true), [114] = (0x2E, true), [115] = (0x30, true), // muet, volume - / +
        [117] = (0x59, false), // pavé =
        [119] = (0x45, true),  // pause (approx.)
        [121] = (0x7E, false), // pavé ,
        [124] = (0x7D, false), // yen
        [125] = (0x5B, true), [126] = (0x5C, true), [127] = (0x5D, true), // Windows G/D, menu
        [139] = (0x5D, true),  // menu
        [158] = (0x6A, true),  // navigateur précédent
        [159] = (0x69, true),  // navigateur suivant
        [163] = (0x19, true), [164] = (0x22, true), [165] = (0x10, true), [166] = (0x24, true), // multimédia
        [172] = (0x32, true),  // accueil navigateur
        [183] = (0x64, false), [184] = (0x65, false), [185] = (0x66, false), [186] = (0x67, false), // F13-F16
        [187] = (0x68, false), [188] = (0x69, false), [189] = (0x6A, false), [190] = (0x6B, false), // F17-F20
        [191] = (0x6C, false), [192] = (0x6D, false), [193] = (0x6E, false), [194] = (0x76, false), // F21-F24
    };

    static bool Map(int code, out ushort scan, out bool ext)
    {
        if (code >= 1 && code <= 88 && code != 84) { scan = (ushort)code; ext = false; return true; }
        if (Extended.TryGetValue(code, out var m)) { scan = m.Scan; ext = m.Ext; return true; }
        scan = 0; ext = false;
        return false;
    }

    public void Apply(ReadOnlySpan<InputEvent> events)
    {
        _batch.Clear();
        foreach (var e in events)
        {
            if (e.Type != 1 || !Map(e.Code, out var scan, out var ext)) continue;
            bool down = e.Value != 0; // 2 = répétition : renvoyée comme un appui, comme un vrai clavier
            if (down) _held.Add(e.Code); else _held.Remove(e.Code);
            _batch.Add(Key(scan, ext, down));
        }
        Native.Send(_batch);
    }

    static Native.INPUT Key(ushort scan, bool ext, bool down) => new()
    {
        type = Native.INPUT_KEYBOARD,
        u = new Native.InputUnion
        {
            ki = new Native.KEYBDINPUT
            {
                wScan = scan,
                dwFlags = Native.KEYEVENTF_SCANCODE | (ext ? Native.KEYEVENTF_EXTENDEDKEY : 0) | (down ? 0 : Native.KEYEVENTF_KEYUP),
            },
        },
    };

    public void Dispose()
    {
        // Relâche tout ce qui était enfoncé au moment de la déconnexion.
        _batch.Clear();
        foreach (var code in _held) if (Map(code, out var s, out var x)) _batch.Add(Key(s, x, false));
        _held.Clear();
        Native.Send(_batch);
    }
}

/// <summary>Souris Bluetooth → souris Windows (mouvements relatifs, molette haute résolution si disponible).</summary>
sealed class MouseSink : ISink
{
    const int REL_X = 0, REL_Y = 1, REL_HWHEEL = 6, REL_WHEEL = 8, REL_WHEEL_HI_RES = 11, REL_HWHEEL_HI_RES = 12;
    const int BTN_LEFT = 272, BTN_RIGHT = 273, BTN_MIDDLE = 274, BTN_SIDE = 275, BTN_EXTRA = 276;

    readonly HashSet<int> _held = new();
    readonly List<Native.INPUT> _batch = new(8);
    bool _seenHiRes; // molette haute résolution (REL_*_HI_RES) : 120 = un cran, comme WHEEL_DELTA

    public void Apply(ReadOnlySpan<InputEvent> events)
    {
        _batch.Clear();
        int dx = 0, dy = 0, wheel = 0, hwheel = 0, wheelLo = 0, hwheelLo = 0;
        foreach (var e in events)
        {
            if (e.Type == 2)
            {
                switch (e.Code)
                {
                    case REL_X: dx += e.Value; break;
                    case REL_Y: dy += e.Value; break;
                    case REL_WHEEL: wheelLo += e.Value; break;
                    case REL_HWHEEL: hwheelLo += e.Value; break;
                    case REL_WHEEL_HI_RES: wheel += e.Value; _seenHiRes = true; break;
                    case REL_HWHEEL_HI_RES: hwheel += e.Value; _seenHiRes = true; break;
                }
            }
            else if (e.Type == 1)
            {
                bool down = e.Value != 0;
                if (down) _held.Add(e.Code); else _held.Remove(e.Code);
                var b = Button(e.Code, down);
                if (b.HasValue) _batch.Add(b.Value);
            }
        }
        if (!_seenHiRes) { wheel = wheelLo * 120; hwheel = hwheelLo * 120; }
        if (dx != 0 || dy != 0) _batch.Insert(0, Mouse(Native.MOUSEEVENTF_MOVE, dx, dy, 0));
        if (wheel != 0) _batch.Add(Mouse(Native.MOUSEEVENTF_WHEEL, 0, 0, wheel));
        if (hwheel != 0) _batch.Add(Mouse(Native.MOUSEEVENTF_HWHEEL, 0, 0, hwheel));
        Native.Send(_batch);
    }

    static Native.INPUT? Button(int code, bool down) => code switch
    {
        BTN_LEFT => Mouse(down ? Native.MOUSEEVENTF_LEFTDOWN : Native.MOUSEEVENTF_LEFTUP, 0, 0, 0),
        BTN_RIGHT => Mouse(down ? Native.MOUSEEVENTF_RIGHTDOWN : Native.MOUSEEVENTF_RIGHTUP, 0, 0, 0),
        BTN_MIDDLE => Mouse(down ? Native.MOUSEEVENTF_MIDDLEDOWN : Native.MOUSEEVENTF_MIDDLEUP, 0, 0, 0),
        BTN_SIDE => Mouse(down ? Native.MOUSEEVENTF_XDOWN : Native.MOUSEEVENTF_XUP, 0, 0, 1),
        BTN_EXTRA => Mouse(down ? Native.MOUSEEVENTF_XDOWN : Native.MOUSEEVENTF_XUP, 0, 0, 2),
        _ => null,
    };

    static Native.INPUT Mouse(uint flags, int dx, int dy, int data) => new()
    {
        type = Native.INPUT_MOUSE,
        u = new Native.InputUnion { mi = new Native.MOUSEINPUT { dx = dx, dy = dy, mouseData = unchecked((uint)data), dwFlags = flags } },
    };

    public void Dispose()
    {
        _batch.Clear();
        foreach (var code in _held) { var b = Button(code, false); if (b.HasValue) _batch.Add(b.Value); }
        _held.Clear();
        Native.Send(_batch);
    }
}
