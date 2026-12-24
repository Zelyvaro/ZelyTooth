using System;
using System.Collections.Generic;
using System.Text;

namespace ZelyTooth;

/// <summary>Messages du service Android (voir Session.java). Petit-boutiste : [u8 type][u32 taille][contenu].</summary>
static class Msg
{
    public const int Hello = 1, Add = 2, Remove = 3, Frame = 4, Grab = 5;
    /// <summary>u16 id, i8 pourcentage (-1 inconnu), u8 état (2 en charge, 3 décharge, 5 pleine).</summary>
    public const int Battery = 7;
    /// <summary>u16 id, u8 drapeaux : 1 barre lumineuse RVB, 2 LED joueur.</summary>
    public const int Caps = 8;
    /// <summary>str clé, str JSON partiel : réglage changé dans l'appli du téléphone.</summary>
    public const int Edit = 9;
    /// <summary>Du PC vers le téléphone : u16 id, u8 moteur fort, u8 moteur faible.</summary>
    public const int Rumble = 6;
    /// <summary>Du PC vers le téléphone : u16 id, str JSON (réglages complets + modèle).</summary>
    public const int Settings = 10;
    /// <summary>Wi-Fi, dans les deux sens : vide, toutes les secondes.</summary>
    public const byte Ping = 11;
    /// <summary>str nom : enceinte / casque Bluetooth où part la musique du téléphone ("" = aucun). Son : voir PcAudio.</summary>
    public const int Speaker = 12;
}

static class BatteryStatus
{
    public const int Charging = 2, Full = 5;
}

/// <summary>Motion / Touchpad : nœuds annexes d'une manette (capteurs de mouvement, pavé tactile PlayStation).</summary>
enum DeviceKind { Other = 0, Gamepad = 1, Keys = 2, Mouse = 3, Motion = 4, Touchpad = 5 }

/// <summary>Un événement evdev : type (1 touche, 2 relatif, 3 absolu, 4 divers), code, valeur.</summary>
readonly record struct InputEvent(ushort Type, ushort Code, int Value);

readonly record struct AbsInfo(int Min, int Max, int Res);

sealed class DeviceInfo
{
    public int Id;
    public DeviceKind Kind;
    public int Vendor, Product;
    public string Name = "";
    public string Uniq = "";
    public readonly Dictionary<int, AbsInfo> Abs = new();
    public readonly HashSet<int> Keys = new();

    public static DeviceInfo Parse(ReadOnlySpan<byte> b)
    {
        var r = new SpanReader(b);
        var d = new DeviceInfo
        {
            Id = r.U16(),
            Kind = (DeviceKind)r.U8(),
            Vendor = r.U16(),
            Product = r.U16(),
        };
        d.Name = r.Str();
        d.Uniq = r.Str();
        int nAbs = r.U16();
        for (int i = 0; i < nAbs; i++) d.Abs[r.U16()] = new AbsInfo(r.I32(), r.I32(), r.I32());
        int nKeys = r.U16();
        for (int i = 0; i < nKeys; i++) d.Keys.Add(r.U16());
        return d;
    }
}

ref struct SpanReader
{
    readonly ReadOnlySpan<byte> _b;
    int _p;
    public SpanReader(ReadOnlySpan<byte> b) { _b = b; _p = 0; }
    public int U8() => _b[_p++];
    public int U16() { int v = _b[_p] | (_b[_p + 1] << 8); _p += 2; return v; }
    public int I32() { int v = _b[_p] | (_b[_p + 1] << 8) | (_b[_p + 2] << 16) | (_b[_p + 3] << 24); _p += 4; return v; }
    public string Str() { int n = U16(); var s = Encoding.UTF8.GetString(_b.Slice(_p, n)); _p += n; return s; }
}
