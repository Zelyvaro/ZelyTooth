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

    /// <summary>Téléphones branchés : numéro de série → état.</summary>
    public static List<(string Serial, State State)> Devices()
    {
        var list = new List<(string, State)>();
        var r = Run(8000, "devices");
        if (r.Code != 0) return list;
        foreach (var raw in r.Output.Split('\n'))
        {
            var line = raw.Trim();
            if (line.Length == 0 || line.StartsWith("List of") || line.StartsWith("*")) continue;
            var parts = line.Split(new[] { '\t', ' ' }, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length < 2) continue;
            // Les appareils Wi-Fi (ip:port) ne sont pas concernés : ZelyTooth passe par l'USB.
            if (parts[0].Contains(':') || parts[0].StartsWith("emulator-")) continue;
            var st = parts[1] switch
            {
                "device" => State.Device,
                "unauthorized" => State.Unauthorized,
                _ => State.Offline,
            };
            list.Add((parts[0], st));
        }
        return list;
    }
}
