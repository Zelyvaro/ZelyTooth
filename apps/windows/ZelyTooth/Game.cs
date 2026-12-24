using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace ZelyTooth;

/// <summary>
/// Un jeu est-il lancé ? Oui si Windows signale une appli Direct3D en plein écran, si un jeu connu tourne,
/// si un programme avec une fenêtre tourne depuis une bibliothèque de jeux (Steam, Epic, Xbox, Riot, EA, Ubisoft,
/// Rockstar, Battle.net), même en fenêtré, ou si une fenêtre (même pas au premier plan, sur n'importe quel écran)
/// couvre tout un écran sans être agrandie. Les fenêtres agrandies, celles du bureau, de la barre des tâches
/// et les calques transparents (habillages, superpositions) ne comptent pas.
/// </summary>
static class Game
{
    static readonly string[] Known =
    {
        "eurotrucks2", "amtrucks", "FortniteClient-Win64-Shipping", "RocketLeague",
        "GTA5", "GTA5_Enhanced", "PlayGTAV", "FiveM", "RDR2", "cs2", "VALORANT-Win64-Shipping",
        "League of Legends", "r5apex", "r5apex_dx12", "cod", "FC25", "FC26",
    };

    static readonly HashSet<string> Shell = new(StringComparer.OrdinalIgnoreCase)
    {
        "Progman", "WorkerW", "Shell_TrayWnd", "Shell_SecondaryTrayWnd", "Windows.UI.Core.CoreWindow",
        "ApplicationFrameWindow", "XamlExplorerHostIslandWindow", "TopLevelWindowForOverflowXamlIsland",
    };

    static readonly HashSet<string> Ignored = new(StringComparer.OrdinalIgnoreCase)
    {
        "explorer", "ShellExperienceHost", "StartMenuExperienceHost", "SearchHost", "TextInputHost",
        "LockApp", "dwm", "ZelyTooth",
        // Applis courantes souvent sans bordure ou étirées sur tout un écran : jamais des jeux.
        "claude", "Discord", "chrome", "msedge", "firefox", "opera", "opera_gx", "brave", "vivaldi", "Code", "Cursor",
        "Spotify", "ms-teams", "Teams", "slack", "WhatsApp", "Telegram", "Notion", "Figma", "obs64",
        "TikTok LIVE Studio", "Steam", "steamwebhelper", "EpicGamesLauncher", "EADesktop", "RiotClientServices",
    };

    static readonly string[] Libraries =
    {
        @"\steamapps\common\", @"\Epic Games\", @"\XboxGames\", @"\Riot Games\",
        @"\EA Games\", @"\Electronic Arts\", @"\Ubisoft Game Launcher\games\", @"\Rockstar Games\",
        @"\Battle.net\", @"\GOG Galaxy\Games\", @"\Games\",
    };

    /// <summary>Lanceurs et outils rangés dans ces dossiers, qui ne sont pas des jeux.</summary>
    static readonly string[] NotGames =
    {
        @"\Launcher\", @"\Steamworks Shared\", @"\wallpaper_engine\", @"\Social Club\", @"\Battle.net\Battle.net",
        @"\Riot Client\", @"\EA Desktop\", @"\Ubisoft Game Launcher\upc", @"\Ubisoft Game Launcher\Uplay",
    };

    public static bool Running() => Detect() != null;

    /// <summary>Nom du jeu détecté, ou null.</summary>
    public static string? Detect()
    {
        if (Fullscreen3D()) return "Direct3D plein écran";
        return KnownGame() ?? LibraryGame() ?? CoveringWindow();
    }

    static bool Fullscreen3D()
    {
        // 3 = QUNS_RUNNING_D3D_FULL_SCREEN, 4 = QUNS_PRESENTATION_MODE
        return SHQueryUserNotificationState(out int s) == 0 && s is 3 or 4;
    }

    static string? KnownGame()
    {
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                var n = p.ProcessName;
                if (n.StartsWith("FiveM_", StringComparison.OrdinalIgnoreCase)) return n;
                foreach (var k in Known)
                    if (n.Equals(k, StringComparison.OrdinalIgnoreCase)) return n;
            }
        }
        return null;
    }

    /// <summary>Programme fenêtré lancé depuis une bibliothèque de jeux.</summary>
    static string? LibraryGame()
    {
        var pids = new HashSet<uint>();
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || GetWindow(h, GW_OWNER) != IntPtr.Zero) return true;
            if (!GetWindowRect(h, out var r) || r.Right - r.Left < 320 || r.Bottom - r.Top < 240) return true;
            GetWindowThreadProcessId(h, out uint pid);
            pids.Add(pid);
            return true;
        }, IntPtr.Zero);
        var path = new StringBuilder(1024);
        foreach (var pid in pids)
        {
            var h = OpenProcess(PROCESS_QUERY_LIMITED_INFORMATION, false, pid);
            if (h == IntPtr.Zero) continue;
            try
            {
                path.Clear();
                int size = path.Capacity;
                if (!QueryFullProcessImageName(h, 0, path, ref size)) continue;
                var p = path.ToString();
                if (Ignored.Contains(Path.GetFileNameWithoutExtension(p))) continue;
                if (NotGames.Any(x => p.Contains(x, StringComparison.OrdinalIgnoreCase))) continue;
                if (Libraries.Any(x => p.Contains(x, StringComparison.OrdinalIgnoreCase))) return Path.GetFileNameWithoutExtension(p);
            }
            finally { CloseHandle(h); }
        }
        return null;
    }

    static string? CoveringWindow()
    {
        string? found = null;
        var cls = new StringBuilder(128);
        EnumWindows((h, _) =>
        {
            if (!IsWindowVisible(h) || IsIconic(h) || IsZoomed(h)) return true;
            long ex = GetWindowLongPtr(h, GWL_EXSTYLE).ToInt64();
            if ((ex & (WS_EX_TRANSPARENT | WS_EX_TOOLWINDOW | WS_EX_NOACTIVATE)) != 0) return true;
            if (DwmGetWindowAttribute(h, DWMWA_CLOAKED, out int cloaked, 4) == 0 && cloaked != 0) return true;
            cls.Clear();
            GetClassName(h, cls, cls.Capacity);
            if (Shell.Contains(cls.ToString())) return true;
            if (!GetWindowRect(h, out var r)) return true;

            var mon = MonitorFromWindow(h, MONITOR_DEFAULTTONULL);
            if (mon == IntPtr.Zero) return true;
            var mi = new MONITORINFO { cbSize = Marshal.SizeOf<MONITORINFO>() };
            if (!GetMonitorInfo(mon, ref mi)) return true;
            var m = mi.rcMonitor;
            if (r.Left > m.Left || r.Top > m.Top || r.Right < m.Right || r.Bottom < m.Bottom) return true;

            GetWindowThreadProcessId(h, out uint pid);
            try
            {
                using var p = Process.GetProcessById((int)pid);
                if (Ignored.Contains(p.ProcessName)) return true;
                found = p.ProcessName + " (plein écran)";
            }
            catch { return true; }
            return false;
        }, IntPtr.Zero);
        return found;
    }

    const int GWL_EXSTYLE = -20, DWMWA_CLOAKED = 14;
    const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    const uint MONITOR_DEFAULTTONULL = 0, PROCESS_QUERY_LIMITED_INFORMATION = 0x1000, GW_OWNER = 4;

    [StructLayout(LayoutKind.Sequential)] struct RECT { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)] struct MONITORINFO { public int cbSize; public RECT rcMonitor, rcWork; public uint dwFlags; }
    delegate bool EnumProc(IntPtr hWnd, IntPtr lParam);

    [DllImport("shell32.dll")] static extern int SHQueryUserNotificationState(out int state);
    [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc cb, IntPtr lParam);
    [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
    [DllImport("user32.dll")] static extern bool IsZoomed(IntPtr h);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongPtrW")] static extern IntPtr GetWindowLongPtr(IntPtr h, int index);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(IntPtr h, StringBuilder name, int max);
    [DllImport("user32.dll")] static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] static extern IntPtr MonitorFromWindow(IntPtr h, uint flags);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern bool GetMonitorInfo(IntPtr mon, ref MONITORINFO mi);
    [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
    [DllImport("user32.dll")] static extern IntPtr GetWindow(IntPtr h, uint cmd);
    [DllImport("kernel32.dll")] static extern IntPtr OpenProcess(uint access, bool inherit, uint pid);
    [DllImport("kernel32.dll")] static extern bool CloseHandle(IntPtr h);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder path, ref int size);
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
}
