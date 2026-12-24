using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace ZelyTooth;

/// <summary>
/// Un jeu est-il lancé ? Oui si Windows signale une appli Direct3D en plein écran, si un jeu connu tourne,
/// ou si une fenêtre (même pas au premier plan, sur n'importe quel écran) couvre tout un écran sans être
/// agrandie : plein écran et plein écran fenêtré des jeux. Les fenêtres agrandies, celles du bureau,
/// de la barre des tâches et les calques transparents (habillages, superpositions) ne comptent pas.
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
    };

    public static bool Running() => Fullscreen3D() || KnownRunning() || CoveringWindow();

    static bool Fullscreen3D()
    {
        // 3 = QUNS_RUNNING_D3D_FULL_SCREEN, 4 = QUNS_PRESENTATION_MODE
        return SHQueryUserNotificationState(out int s) == 0 && s is 3 or 4;
    }

    static bool KnownRunning()
    {
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                var n = p.ProcessName;
                if (n.StartsWith("FiveM_", StringComparison.OrdinalIgnoreCase)) return true;
                foreach (var k in Known)
                    if (n.Equals(k, StringComparison.OrdinalIgnoreCase)) return true;
            }
        }
        return false;
    }

    static bool CoveringWindow()
    {
        bool found = false;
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
            }
            catch { return true; }
            found = true;
            return false;
        }, IntPtr.Zero);
        return found;
    }

    const int GWL_EXSTYLE = -20, DWMWA_CLOAKED = 14;
    const long WS_EX_TRANSPARENT = 0x20, WS_EX_TOOLWINDOW = 0x80, WS_EX_NOACTIVATE = 0x08000000;
    const uint MONITOR_DEFAULTTONULL = 0;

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
    [DllImport("dwmapi.dll")] static extern int DwmGetWindowAttribute(IntPtr h, int attr, out int value, int size);
}
