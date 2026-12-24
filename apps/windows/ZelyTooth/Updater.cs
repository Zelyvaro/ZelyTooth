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

enum UpdatePhase { None, Downloading, WaitingGame, Ready, Installing, Failed }

/// <summary>
/// Mise à jour depuis les releases GitHub, visible de bout en bout :
/// vérifie au lancement puis toutes les 5 min, télécharge l'installeur (barre de progression dans la fenêtre),
/// contrôle son empreinte SHA-256 (donnée par GitHub), attend qu'aucun jeu ne tourne (<see cref="Game"/>,
/// deux contrôles d'affilée à 30 s d'écart), puis lance l'installeur avec sa fenêtre de progression.
/// L'installeur ferme ZelyTooth, installe, puis le relance fenêtre ouverte.
/// Journal : %LOCALAPPDATA%\ZelyTooth\mise-a-jour.log (et le journal de l'installeur à côté).
/// </summary>
sealed class Updater
{
    const string Asset = "ZelyTooth-Windows-x64-Setup.exe";
    static readonly string Api = Environment.GetEnvironmentVariable("ZELYTOOTH_UPDATE_API")
        ?? "https://api.github.com/repos/PrimeSyntaxTiktok/ZelyTooth/releases/latest";
    /// <summary>Essai de la mise à jour sans toucher au vrai ZelyTooth : autre verrou, pas de téléphone, autres fichiers.</summary>
    public static readonly bool Test = Environment.GetEnvironmentVariable("ZELYTOOTH_TEST") == "1";
    public static readonly string Dir = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), Test ? "ZelyTooth-Test" : "ZelyTooth");
    static readonly string LogFile = Path.Combine(Dir, "mise-a-jour.log");

    readonly Action _prepare, _quit;
    readonly HttpClient _http = new() { Timeout = TimeSpan.FromMinutes(10) };

    public event Action? Changed;
    public UpdatePhase Phase { get; private set; }
    public string Target { get; private set; } = "";
    public double Progress { get; private set; }
    public string Failure { get; private set; } = "";
    static readonly string Attempts = Path.Combine(Dir, "mise-a-jour-essais.txt");

    /// <param name="prepare">Arrête la session en cours (l'installeur arrête lui-même le serveur ADB de son dossier).</param>
    /// <param name="quit">Ferme ZelyTooth.</param>
    public Updater(Action prepare, Action quit)
    {
        _prepare = prepare;
        _quit = quit;
        _http.DefaultRequestHeaders.UserAgent.ParseAdd("ZelyTooth/" + Link.Version);
        _http.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
        // Pas de mise à jour pour une version lancée depuis le dossier de compilation.
        if (AppContext.BaseDirectory.Contains(@"\bin\", StringComparison.OrdinalIgnoreCase)) return;
        _ = Task.Run(Loop);
    }

    void Set(UpdatePhase phase, double progress = 0)
    {
        Phase = phase;
        Progress = progress;
        Changed?.Invoke();
    }

    public static void Log(string line)
    {
        try
        {
            Directory.CreateDirectory(Dir);
            File.AppendAllText(LogFile, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss} [{Link.Version}] {line}{Environment.NewLine}");
        }
        catch { }
    }

    async Task Loop()
    {
        await Task.Delay(TimeSpan.FromSeconds(5));
        var lastCheck = DateTime.MinValue;
        string? ready = null;
        int calm = 0;
        while (true)
        {
            try
            {
                if (ready == null && DateTime.UtcNow - lastCheck > TimeSpan.FromMinutes(5))
                {
                    lastCheck = DateTime.UtcNow;
                    ready = await Fetch();
                }
                if (ready != null)
                {
                    var game = Game.Detect();
                    if (game != null)
                    {
                        if (Phase != UpdatePhase.WaitingGame) Log($"{Target} prête, en attente : jeu détecté ({game})");
                        calm = 0;
                        Set(UpdatePhase.WaitingGame, 1);
                    }
                    else if (++calm >= 2)
                    {
                        Install(ready);
                        return;
                    }
                    else Set(UpdatePhase.Ready, 1);
                }
            }
            catch (Exception e)
            {
                Log("erreur : " + e.Message);
                ready = null;
                calm = 0;
                Failure = e is GiveUp ? "Échec de l'installation" : "Échec · nouvel essai dans 5 min";
                Set(UpdatePhase.Failed, 1);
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

        Target = latest.ToString(3);
        // Deux installations de cette version déjà lancées sans résultat : on n'insiste pas (pas de fermetures en boucle).
        if (Tries(Target) >= 2) throw new GiveUp($"{Target} déjà tentée deux fois sans succès, journal : installeur.log");
        Log($"version {Target} trouvée, téléchargement");
        Set(UpdatePhase.Downloading);
        var dir = Path.Combine(Path.GetTempPath(), "ZelyTooth-update");
        Directory.CreateDirectory(dir);
        var file = Path.Combine(dir, $"ZelyTooth-{Target}-Setup.exe");
        using (var resp = await _http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead))
        {
            resp.EnsureSuccessStatusCode();
            long total = resp.Content.Headers.ContentLength ?? asset.GetProperty("size").GetInt64();
            await using var src = await resp.Content.ReadAsStreamAsync();
            await using var dst = File.Create(file);
            var buf = new byte[81920];
            long done = 0;
            var last = Environment.TickCount64;
            int n;
            while ((n = await src.ReadAsync(buf)) > 0)
            {
                await dst.WriteAsync(buf.AsMemory(0, n));
                done += n;
                if (Environment.TickCount64 - last > 100 && total > 0)
                {
                    last = Environment.TickCount64;
                    Set(UpdatePhase.Downloading, Math.Min(1, (double)done / total));
                }
            }
        }

        string hash;
        await using (var f = File.OpenRead(file)) hash = Convert.ToHexString(await SHA256.HashDataAsync(f));
        if (!string.Equals(hash, digest["sha256:".Length..], StringComparison.OrdinalIgnoreCase))
        {
            File.Delete(file);
            throw new IOException("empreinte de l'installeur incorrecte");
        }
        Log($"{Target} téléchargée et vérifiée");
        Set(UpdatePhase.Downloading, 1);
        return file;
    }

    sealed class GiveUp(string m) : Exception(m);

    static int Tries(string target)
    {
        try
        {
            var p = File.ReadAllText(Attempts).Split(' ');
            return p.Length == 2 && p[0] == target && int.TryParse(p[1], out int n) ? n : 0;
        }
        catch { return 0; }
    }

    void Install(string file)
    {
        Set(UpdatePhase.Installing, 1);
        Log($"installation de {Target}");
        string setupLog = Path.Combine(Dir, "installeur.log");
        // /SILENT : la fenêtre de progression de l'installeur s'affiche, sans question. /SHOW : rouvrir la fenêtre ensuite.
        // Si le lancement échoue (antivirus…), l'exception remonte et ZelyTooth reste ouvert.
        // Même dossier que la version en place. Installée pour tous les utilisateurs (Program Files) : /ALLUSERS, Windows demande l'accord.
        string dir = AppContext.BaseDirectory.TrimEnd('\\');
        bool all = dir.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), StringComparison.OrdinalIgnoreCase)
                || dir.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), StringComparison.OrdinalIgnoreCase);
        string args = $"/SILENT /SUPPRESSMSGBOXES /NORESTART /SHOW \"/DIR={dir}\" \"/LOG={setupLog}\"" + (all ? " /ALLUSERS" : "");
        File.WriteAllText(Attempts, $"{Target} {Tries(Target) + 1}");
        Log("installeur : " + args);
        Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
        // L'installeur met une seconde à se décompresser : on rend la manette pendant ce temps.
        try { _prepare(); } catch (Exception e) { Log("préparation : " + e.Message); }
        Thread.Sleep(1000);
        _quit();
    }
}
