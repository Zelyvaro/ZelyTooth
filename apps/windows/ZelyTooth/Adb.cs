using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;

namespace ZelyTooth;

/// <summary>Appels à adb.exe (livré avec ZelyTooth, sinon celui du PATH / platform-tools).</summary>
static class Adb
{
    public static readonly string Exe = Find();

    static string Find()
    {
        string here = Path.Combine(AppContext.BaseDirectory, "adb", "adb.exe");
        if (File.Exists(here)) return here;
        string user = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "platform-tools", "adb.exe");
        if (File.Exists(user)) return user;
        string local = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Android", "Sdk", "platform-tools", "adb.exe");
        if (File.Exists(local)) return local;
        return "adb.exe";
    }

    public readonly record struct Result(int Code, string Output);

    public static ProcessStartInfo Info(params string[] args)
    {
        var psi = new ProcessStartInfo(Exe)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
        };
        foreach (var a in args) psi.ArgumentList.Add(a);
        return psi;
    }

    public static Result Run(int timeoutMs, params string[] args)
    {
        try
        {
            using var p = Process.Start(Info(args))!;
            var sb = new StringBuilder();
            p.OutputDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            p.ErrorDataReceived += (_, e) => { if (e.Data != null) lock (sb) sb.AppendLine(e.Data); };
            p.BeginOutputReadLine();
            p.BeginErrorReadLine();
            if (!p.WaitForExit(timeoutMs))
            {
                try { p.Kill(true); } catch { }
                return new Result(-1, "timeout");
            }
            p.WaitForExit();
            lock (sb) return new Result(p.ExitCode, sb.ToString());
        }
        catch (Exception e)
        {
            return new Result(-2, e.Message);
        }
    }

    public enum State { Device, Unauthorized, Offline }

    /// <summary>Téléphones vus par ADB : numéro de série → état, et s'ils passent par le Wi-Fi (débogage sans fil).</summary>
    public static List<(string Serial, State State, bool Wifi)> Devices()
    {
        var list = new List<(string, State, bool)>();
        var r = Run(8000, "devices");
        if (r.Code != 0) return list;
        foreach (var raw in r.Output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of") || line.StartsWith("*")) continue;
            var parts = line.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2 || parts[0].StartsWith("emulator-")) continue;
            bool wifi = parts[0].Contains(':') || parts[0].Contains("._adb-tls-connect.");
            var st = parts[1] switch
            {
                "device" => State.Device,
                "unauthorized" => State.Unauthorized,
                _ => State.Offline,
            };
            list.Add((parts[0], st, wifi));
        }
        return list;
    }

    /// <summary>
    /// Téléphones annoncés sur le réseau local avec le débogage sans fil allumé :
    /// nom d'instance (« adb-&lt;numéro de série&gt;-xxxxxx ») et adresse ip:port.
    /// </summary>
    public static List<(string Name, string Address)> Wireless()
    {
        var list = new List<(string, string)>();
        var r = Run(5000, "mdns", "services");
        if (r.Code != 0) return list;
        foreach (var raw in r.Output.Split('\n'))
        {
            var parts = raw.Trim().Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 3 || !parts[1].StartsWith("_adb-tls-connect.")) continue;
            list.Add((parts[0], parts[2]));
        }
        return list;
    }
}
