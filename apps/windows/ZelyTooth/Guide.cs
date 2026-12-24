namespace ZelyTooth;

/// <summary>Guide pas à pas : mode développeur, débogage USB et sans fil, selon la marque du téléphone.</summary>
static class Guide
{
    public sealed record Brand(string Name, string Developer, string Options, string[] Extra);

    public static readonly Brand[] Brands =
    {
        new("Samsung",
            "Paramètres › À propos du téléphone › Informations sur le logiciel, puis touche 7 fois « Numéro de version ».",
            "Paramètres › Options de développement (tout en bas)",
            new[]
            {
                "Paramètres › Sécurité et confidentialité › Bloqueur automatique › désactive-le : il coupe le débogage USB.",
                "Désactive aussi sa réactivation automatique, sinon il se rallume au bout de 30 minutes.",
                "Le PC ne voit pas le téléphone : installe le pilote « Samsung USB Driver » sur le PC.",
            }),
        new("Xiaomi · Redmi · POCO",
            "Paramètres › À propos du téléphone, puis touche 7 fois « Version d'OS » (HyperOS) ou « Version MIUI ».",
            "Paramètres › Paramètres supplémentaires › Options pour les développeurs",
            new[] { "Active aussi « Installer via USB » et « Débogage USB (paramètres de sécurité) ». Xiaomi demande une carte SIM et un compte Xiaomi." }),
        new("Oppo · Realme · OnePlus",
            "Paramètres › À propos de l'appareil › Version, puis touche 7 fois « Numéro de version ».",
            "Paramètres › Paramètres supplémentaires (ou Système) › Options pour les développeurs",
            new[] { "Active aussi « Désactiver la surveillance des autorisations » si l'option existe." }),
        new("Google Pixel",
            "Paramètres › À propos du téléphone, puis touche 7 fois « Numéro de build ».",
            "Paramètres › Système › Options pour les développeurs",
            System.Array.Empty<string>()),
        new("Honor · Huawei",
            "Paramètres › À propos du téléphone, puis touche 7 fois « Numéro de build ».",
            "Paramètres › Système et mises à jour › Options pour les développeurs",
            new[] { "Active aussi « Autoriser le débogage ADB en mode Charge uniquement »." }),
        new("Vivo · iQOO",
            "Paramètres › À propos du téléphone, puis touche 7 fois « Version logicielle ».",
            "Paramètres › Gestion du système › Options pour les développeurs",
            System.Array.Empty<string>()),
        new("Motorola · Nothing · autres",
            "Paramètres › À propos du téléphone, puis touche 7 fois « Numéro de build ».",
            "Paramètres › Système › Options pour les développeurs",
            System.Array.Empty<string>()),
    };

    /// <summary>Étapes (titre, texte) pour une marque.</summary>
    public static (string Title, string[] Lines)[] Steps(Brand b) => new[]
    {
        ("Activer le mode développeur", new[]
        {
            b.Developer,
            "Entre ton code si demandé : « Vous êtes développeur » s'affiche.",
        }),
        ("Activer le débogage USB", new[] { $"{b.Options} › active « Débogage USB »." }.Concat(b.Extra)),
        ("Brancher au PC", new[]
        {
            "Branche le câble, ZelyTooth ouvert.",
            "Sur le téléphone, coche « Toujours autoriser » puis « Autoriser ».",
            "ZelyTooth installe son appli et se connecte.",
        }),
        ("Passer en Wi-Fi", new[]
        {
            "Après le premier branchement, ZelyTooth allume le débogage sans fil tout seul.",
            "Accepte « Autoriser le débogage sans fil sur ce réseau » avec « Toujours autoriser ».",
            "Téléphone et PC sur le même réseau : débranche, la connexion passe en Wi-Fi.",
            "Le Wi-Fi demande une bonne connexion (signal fort, 5 GHz si possible) : sinon, garde le câble USB.",
            $"À la main : {b.Options} › « Débogage sans fil ».",
        }),
    };

    public const string Search = "Menu introuvable : tape « développeur » dans la recherche des Paramètres.";

    /// <summary>Espaces insécables du français : « », : et › ne partent pas seuls à la ligne.</summary>
    public static string Fr(string s) =>
        s.Replace("« ", "«\u00A0").Replace(" »", "\u00A0»").Replace(" :", "\u00A0:").Replace(" ›", "\u00A0›");

    static string[] Concat(this string[] a, string[] b)
    {
        var r = new string[a.Length + b.Length];
        a.CopyTo(r, 0);
        b.CopyTo(r, a.Length);
        return r;
    }
}
