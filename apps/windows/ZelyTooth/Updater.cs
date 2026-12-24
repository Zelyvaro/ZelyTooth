using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;

namespace ZelyTooth;

/// <summary>
/// Mise à jour depuis les releases GitHub : vérifie au lancement puis toutes les 5 min, télécharge l'installeur,
/// contrôle son empreinte SHA-256 (donnée par GitHub) et l'installe en silence dès qu'aucun jeu n'est lancé
/// (voir <see cref="Game"/>), pour ne jamais couper une partie. L'installeur relance ZelyTooth ensuite.
/// </summary>
sealed class Updater
{
    const string Api = "https://api.github.com/repos/PrimeSyntaxTiktok/ZelyTooth/releases/latest";
    const string Asset = "ZelyTooth-Windows-x64-Setup.exe";

    readonly Action _quit;
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(10) };
    string? _ready; // installeur téléchargé et vérifié, en attente d'un moment calme

    readonly Func<bool> _visible;

    public Updater(Func<bool> visible, Action quit)
    {
        _visible = visible;
        _quit = quit;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ZelyTooth/" + Link.Version);
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        // Pas de mise à jour pour une version lancée depuis le dossier de compilation.
        if (AppContext.BaseDirectory.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase)) return;
        _ = Task.Run(Loop);
    }

    async Task Loop()
    {
        await Task.Delay(TimeSpan.FromSeconds(5));
        var lastCheck = DateTime.MinValue;
        while (true)
        {
            try
            {
                if (_ready == null && DateTime.UtcNow - lastCheck > TimeSpan.FromMinutes(5))
                {
                    lastCheck = DateTime.UtcNow;
                    _ready = await Fetch();
                }
                if (_ready != null && !Game.Running()) { Install(_ready); return; }
            }
            catch (Exception e)
            {
                Debug.WriteLine("zelytooth-update: " + e.Message);
            }
            await Task.Delay(TimeSpan.FromSeconds(30));
        }
    }

    async Task<string?> Fetch()
    {
        using var doc = JsonDocument.Parse(await _http.GetStringAsync(Api));
        var root = doc.RootElement;
        if (root.TryGetProperty("draft", out var d) && d.GetBoolean()) return null;
        if (root.TryGetProperty("prerelease", out var p) && p.GetBoolean()) return null;
        var tag = root.GetProperty("tag_name").GetString() ?? "";
        if (!System.Version.TryParse(tag.TrimStart('v').Split('-')[0], out var latest)) return null;
        if (!System.Version.TryParse(Link.Version, out var current) || latest <= current) return null;

        var asset = root.GetProperty("assets").EnumerateArray().FirstOrDefault(a => a.GetProperty("name").GetString() == Asset);
        if (asset.ValueKind != JsonValueKind.Object) return null;
        var url = asset.GetProperty("browser_download_url").GetString();
        var digest = asset.TryGetProperty("digest", out var dg) ? dg.GetString() : null;
        if (url == null || digest == null || !digest.StartsWith("sha256:")) return null;

        var dir = Path.Combine(Path.GetTempPath(), "ZelyTooth-update");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"ZelyTooth-{latest}-Setup.exe");
        await using (var src = await _http.GetStreamAsync(url))
        await using (var dst = File.Create(file))
            await src.CopyToAsync(dst);

        string hash;
        await using (var f = File.OpenRead(file)) hash = Convert.ToHexString(await SHA256.HashDataAsync(f));
        if (!string.Equals(hash, digest["sha256:".Length..], StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(file);
            return null;
        }
        return file;
    }

    void Install(string file)
    {
        Process.Start(new ProcessStartInfo(file, "/VERYSILENT /SUPPRESSMSGBOXES /NORESTART" + (_visible() ? " /SHOW" : "")) { UseShellExecute = true });
        Thread.Sleep(500);
        _quit();
    }
}
