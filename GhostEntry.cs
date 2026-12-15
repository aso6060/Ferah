using System.Diagnostics;
using System.IO;
using Microsoft.Win32;

namespace Ferah;

public static class GhostEntry
{
    const string Command = "--kayit-sil";
    const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    public static bool IsGone(string command, string? folder)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        string exe;
        if (command.StartsWith('"')) exe = command.IndexOf('"', 1) is > 1 and var end ? command[1..end] : "";
        else exe = command.IndexOf(".exe", StringComparison.OrdinalIgnoreCase) is > 0 and var dot ? command[..(dot + 4)] : "";
        if (!Path.IsPathFullyQualified(exe) || exe.StartsWith(@"\\") || !Directory.Exists(Path.GetPathRoot(exe)) || File.Exists(exe) || Directory.Exists(Path.GetDirectoryName(exe))) return false;
        folder = folder?.Trim('"', ' ');
        return string.IsNullOrEmpty(folder) || Path.IsPathFullyQualified(folder) && Directory.Exists(Path.GetPathRoot(folder)) && !Directory.Exists(folder);
    }

    public static bool Remove(ProgramEntry p)
    {
        if (!p.Gone || !Backup(p)) return false;
        if (p.Hive == RegistryHive.CurrentUser) return Delete(p.Hive, p.View, p.Key);
        var start = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas", WindowStyle = ProcessWindowStyle.Hidden };
        start.ArgumentList.Add(Command);
        start.ArgumentList.Add(p.View == RegistryView.Registry32 ? "32" : "64");
        start.ArgumentList.Add(p.Key);
        using var run = Process.Start(start);
        run?.WaitForExit();
        return run?.ExitCode == 0;
    }

    public static int? TryRunElevated(string[] args) =>
        args is not [Command, var view, var key] ? null : Delete(RegistryHive.LocalMachine, view == "32" ? RegistryView.Registry32 : RegistryView.Registry64, key) ? 0 : 1;

    static bool Delete(RegistryHive hive, RegistryView view, string key)
    {
        if (key.Length == 0 || key.Contains('\\')) return false;
        using var root = RegistryKey.OpenBaseKey(hive, view);
        using (var entry = root.OpenSubKey($@"{Uninstall}\{key}"))
            if (entry?.GetValue("UninstallString") is not string command || !IsGone(command, entry.GetValue("InstallLocation") as string)) return false;
        try
        {
            using var all = root.OpenSubKey(Uninstall, writable: true);
            all!.DeleteSubKeyTree(key);
            return true;
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return false; }
    }

    public static string BackupFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ferah", "Kayıt yedekleri");

    static bool Backup(ProgramEntry p)
    {
        Directory.CreateDirectory(BackupFolder);
        var name = string.Concat(p.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        var file = Path.Combine(BackupFolder, $"{name} {DateTime.Now:yyyyMMdd-HHmmss}.reg");
        var start = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "reg.exe")) { CreateNoWindow = true, UseShellExecute = false };
        foreach (var a in new[] { "export", $@"{(p.Hive == RegistryHive.CurrentUser ? "HKCU" : "HKLM")}\{Uninstall}\{p.Key}", file, "/y", p.View == RegistryView.Registry32 ? "/reg:32" : "/reg:64" }) start.ArgumentList.Add(a);
        using var run = Process.Start(start);
        run?.WaitForExit();
        return run?.ExitCode == 0 && File.Exists(file);
    }
}
