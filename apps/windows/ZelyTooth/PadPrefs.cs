using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace ZelyTooth;

/// <summary>
/// Réglages d'une manette physique. Gardés sur le PC, envoyés au téléphone (lumières, affichage dans l'appli)
/// et modifiables des deux côtés. Noms JSON partagés avec Session.java et MainActivity.java.
/// </summary>
sealed class PadSettings
{
    /// <summary>"xbox360", "ds4" ou "" (selon le modèle).</summary>
    public string Emulation { get; set; } = "";
    public int Rumble { get; set; } = 100;
    public int DeadzoneL { get; set; } = 5;
    public int DeadzoneR { get; set; } = 5;
    /// <summary>Inverse A/B et X/Y (disposition Nintendo ↔ Xbox).</summary>
    public bool Swap { get; set; }
    /// <summary>"#RRGGBB", ou "" pour la couleur d'origine.</summary>
    public string Color { get; set; } = "";
    public int Brightness { get; set; } = 100;
    /// <summary>0 = laissé au téléphone, 1 à 4.</summary>
    public int Player { get; set; }
    /// <summary>Seuil d'alerte en %, 0 = pas d'alerte.</summary>
    public int LowBattery { get; set; } = 20;

    public Emulation EmulationFor(PadModel m) => Emulation switch
    {
        "ds4" => ZelyTooth.Emulation.DualShock4,
        "xbox360" => ZelyTooth.Emulation.Xbox360,
        _ => m.Default,
    };

    public PadSettings Clone() => (PadSettings)MemberwiseClone();

    /// <summary>Applique un changement partiel venu du téléphone (valeurs bornées).</summary>
    public void Merge(JsonObject set)
    {
        foreach (var (k, v) in set)
        {
            if (v == null) continue;
            try
            {
                switch (k)
                {
                    case "emulation": Emulation = v.GetValue<string>() is "ds4" or "xbox360" or "" ? v.GetValue<string>() : Emulation; break;
                    case "rumble": Rumble = Math.Clamp(v.GetValue<int>(), 0, 100); break;
                    case "deadzoneL": DeadzoneL = Math.Clamp(v.GetValue<int>(), 0, 30); break;
                    case "deadzoneR": DeadzoneR = Math.Clamp(v.GetValue<int>(), 0, 30); break;
                    case "swap": Swap = v.GetValue<bool>(); break;
                    case "color":
                        string c = v.GetValue<string>();
                        if (c.Length == 0 || (c.Length == 7 && c[0] == '#' && int.TryParse(c.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out _))) Color = c.ToUpperInvariant();
                        break;
                    case "brightness": Brightness = Math.Clamp(v.GetValue<int>(), 0, 100); break;
                    case "player": Player = Math.Clamp(v.GetValue<int>(), 0, 4); break;
                    case "lowBattery": LowBattery = Math.Clamp(v.GetValue<int>(), 0, 50); break;
                }
            }
            catch { /* valeur du mauvais type : ignorée */ }
        }
    }
}

/// <summary>Réglages par manette physique (fabricant, modèle, adresse Bluetooth), dans %LOCALAPPDATA%\ZelyTooth.</summary>
static class PadPrefs
{
    public static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.Never,
    };

    static readonly string File_ = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ZelyTooth", "manettes.json");
    static readonly object Lock = new();
    static Dictionary<string, PadSettings>? _map;

    public static string Key(DeviceInfo i) => $"{i.Vendor:x4}:{i.Product:x4}:{i.Uniq}";

    public static PadSettings Get(DeviceInfo i)
    {
        lock (Lock) return Load().TryGetValue(Key(i), out var s) ? s.Clone() : new PadSettings();
    }

    public static void Set(DeviceInfo i, PadSettings s)
    {
        lock (Lock)
        {
            var m = Load();
            m[Key(i)] = s.Clone();
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
                File.WriteAllText(File_, JsonSerializer.Serialize(m, Json));
            }
            catch { }
        }
    }

    static Dictionary<string, PadSettings> Load()
    {
        if (_map != null) return _map;
        try { _map = JsonSerializer.Deserialize<Dictionary<string, PadSettings>>(File.ReadAllText(File_), Json); } catch { }
        return _map ??= new();
    }
}
