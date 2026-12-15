using System.Diagnostics;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Ferah;

public sealed record ProgramEntry(string Name, string Publisher, long Bytes, string UninstallCommand, RegistryHive Hive, RegistryView View, string Key, string? Icon, string? StorePackage = null, string? Folder = null, bool Gone = false, string? Store = null)
{
    public string Subtitle => Gone ? "Dosyaları silinmiş, yalnızca kaydı kalmış" : ProgramSize.IsWebApp(this) ? "Tarayıcıdan eklenmiş site kısayolu" : Store == Games.LooseStore ? $"Kaldırma kaydı yok · {Folder}" : Store is null ? Publisher : Publisher.Length > 0 && Publisher != Store ? $"{Store} · {Publisher}" : Store;
    public bool IsGame { get; set; }
    public ShownSize Size { get; } = new();
    public Verdict? Risk => AppRisk.Of(this);
    public string Letter => Name[..1].ToUpper();
}

public static partial class Programs
{
    const string Uninstall = @"Software\Microsoft\Windows\CurrentVersion\Uninstall";

    public static List<ProgramEntry> Classic()
    {
        var list = new List<ProgramEntry>();
        Read(RegistryHive.LocalMachine, RegistryView.Registry64);
        Read(RegistryHive.LocalMachine, RegistryView.Registry32);
        Read(RegistryHive.CurrentUser, RegistryView.Registry64);
        return [.. list.DistinctBy(p => (p.Name, p.UninstallCommand))];

        void Read(RegistryHive hive, RegistryView view)
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var all = root.OpenSubKey(Uninstall);
            foreach (var id in all?.GetSubKeyNames() ?? [])
            {
                using var k = all!.OpenSubKey(id);
                if (k?.GetValue("DisplayName") is not string name || string.IsNullOrWhiteSpace(name)) continue;
                if (k.GetValue("SystemComponent") is 1 || k.GetValue("NoRemove") is 1 || k.GetValue("ParentKeyName") is string) continue;
                var command = k.GetValue("WindowsInstaller") is 1 && Guid.TryParse(id, out _)
                    ? $"msiexec.exe /x {id}"
                    : k.GetValue("UninstallString") as string;
                if (string.IsNullOrWhiteSpace(command)) continue;
                var size = k.GetValue("EstimatedSize") is int kb ? (long)(uint)kb * 1024 : 0;
                var gone = GhostEntry.IsGone(command, k.GetValue("InstallLocation") as string);
                list.Add(new(name.Trim(), (k.GetValue("Publisher") as string ?? "").Trim(), gone ? 0 : size, command, hive, view, id, FindIcon(k), Folder: (k.GetValue("InstallLocation") as string)?.Trim('"', ' '), Gone: gone));
            }
        }
    }

    static string? FindIcon(RegistryKey k)
    {
        var icon = Environment.ExpandEnvironmentVariables(k.GetValue("DisplayIcon") as string ?? "").Trim();
        var comma = icon.LastIndexOf(',');
        if (comma > 0 && int.TryParse(icon[(comma + 1)..], out _)) icon = icon[..comma];
        icon = icon.Trim('"', ' ');
        var found = File.Exists(icon) ? icon : null;
        if (found is not null && !Path.GetFileName(found).Contains("unins", StringComparison.OrdinalIgnoreCase)) return found;
        var folder = (k.GetValue("InstallLocation") as string ?? "").Trim('"', ' ');
        if (folder.Length == 0 && found is not null) folder = Path.GetDirectoryName(found)!;
        if (folder.Length <= 3 || !Directory.Exists(folder)) return found;
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*.exe").Where(f => !f.Name.Contains("unins", StringComparison.OrdinalIgnoreCase))
                .MaxBy(f => f.Length)?.FullName ?? found;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return found; }
    }

    public static List<string> InstallFolders()
    {
        var list = new List<string>();
        foreach (var (hive, view) in new[] { (RegistryHive.LocalMachine, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.CurrentUser, RegistryView.Registry64) })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var all = root.OpenSubKey(Uninstall);
            foreach (var id in all?.GetSubKeyNames() ?? [])
            {
                using var k = all!.OpenSubKey(id);
                if (k?.GetValue("InstallLocation") is string path && path.Trim('"', ' ') is { Length: > 3 } clean) list.Add(clean.Replace('/', '\\'));
            }
        }
        list.AddRange(Games.Folders());
        return list;
    }

    public static bool StillInstalled(ProgramEntry p)
    {
        if (p.Store is not null) return Directory.Exists(p.Folder) && (p.Icon is null || File.Exists(p.Icon));
        using var root = RegistryKey.OpenBaseKey(p.Hive, p.View);
        using var key = root.OpenSubKey($@"{Uninstall}\{p.Key}");
        return key is not null;
    }

    public static (string File, string Args)? Parse(string command)
    {
        command = Environment.ExpandEnvironmentVariables(command.Trim());
        if (command.StartsWith('"'))
        {
            var end = command.IndexOf('"', 1);
            return end > 1 ? (command[1..end], command[(end + 1)..].Trim()) : null;
        }
        for (var i = command.IndexOf(' '); i > 0; i = command.IndexOf(' ', i + 1))
            if (File.Exists(command[..i])) return (command[..i], command[(i + 1)..].Trim());
        if (File.Exists(command)) return (command, "");
        var exe = CommandName().Match(command);
        return exe.Success ? (exe.Groups[1].Value, exe.Groups[2].Value.Trim()) : null;
    }

    [GeneratedRegex(@"^([\w.-]+)(\s.*)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CommandName();

    public static Process? StartUninstaller(ProgramEntry p)
    {
        var (file, args) = Parse(p.UninstallCommand) ?? throw new FileNotFoundException("Kaldırma komutu okunamadı.");
        return Process.Start(new ProcessStartInfo(file, args) { UseShellExecute = true });
    }

    public static async Task<List<ProgramEntry>> StoreAsync()
    {
        const string script = """
            $n=@{}; Get-StartApps | Where-Object AppID -like '*!*' | ForEach-Object { $n[$_.AppID.Split('!')[0]]=$_ }
            $r=@(Get-AppxPackage | Where-Object { -not $_.IsFramework -and -not $_.NonRemovable -and $_.SignatureKind -eq 'Store' -and $n[$_.PackageFamilyName] } |
              ForEach-Object { $a=$n[$_.PackageFamilyName]; [pscustomobject]@{ n=$a.Name; i=$a.AppID; p=$_.PackageFullName; f=$_.InstallLocation } })
            ConvertTo-Json -Compress -InputObject $r
            """;
        var (code, output) = await PowerShellAsync(script);
        if (code != 0 || output.Length == 0) return [];
        using var json = JsonDocument.Parse(output);
        return [.. json.RootElement.EnumerateArray().Select(e =>
            new ProgramEntry(e.GetProperty("n").GetString()!, "Microsoft Store", 0, "", default, default, "", @"shell:AppsFolder\" + e.GetProperty("i").GetString(), e.GetProperty("p").GetString(), e.GetProperty("f").GetString()))];
    }

    public static async Task<bool> RemoveStoreAsync(string package)
    {
        if (!PackageName().IsMatch(package)) return false;
        return (await PowerShellAsync($"Remove-AppxPackage -Package '{package}' -ErrorAction Stop")).Code == 0;
    }

    [GeneratedRegex(@"^[\w.~-]+$")]
    private static partial Regex PackageName();

    static async Task<(int Code, string Output)> PowerShellAsync(string script)
    {
        script = "$ProgressPreference='SilentlyContinue';[Console]::OutputEncoding=[Text.Encoding]::UTF8;" + script;
        var exe = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        using var p = Process.Start(new ProcessStartInfo(exe, "-NoProfile -NonInteractive -EncodedCommand " + Convert.ToBase64String(Encoding.Unicode.GetBytes(script)))
        {
            CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8
        })!;
        var output = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        return (p.ExitCode, output.Trim('﻿', ' ', '\r', '\n'));
    }
}
