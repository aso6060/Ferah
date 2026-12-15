using System.ComponentModel;
using System.Diagnostics;
using System.IO;

namespace Ferah;

public static class DeepClean
{
    const string Flag = "--windows-temizle";
    const string Components = "bilesen";

    static readonly string Windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);

    static readonly (string Id, string Name, string Path, int Days)[] Places =
    [
        ("temp", "Windows geçici dosyaları", Path.Combine(Windows, "Temp"), 2),
        ("systemtemp", "Windows sistem geçici dosyaları", Path.Combine(Windows, "SystemTemp"), 2),
        ("guncelleme", "Eski Windows Update indirmeleri", Path.Combine(Windows, @"SoftwareDistribution\Download"), 7),
        ("minidump", "Mavi ekran kayıtları", Path.Combine(Windows, "Minidump"), 7),
        ("canlidump", "Çekirdek çökme kayıtları", Path.Combine(Windows, "LiveKernelReports"), 7),
        ("bellek", "Tam bellek dökümü", Path.Combine(Windows, "MEMORY.DMP"), 7),
        ("kayitlar", "Eski Windows kayıtları", Path.Combine(Windows, "Logs"), 30),
        ("rapor", "Sistem hata raporları", Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), @"Microsoft\Windows\WER"), 7)
    ];

    public static IEnumerable<CleanItem> Scan()
    {
        foreach (var (id, name, path, days) in Places)
        {
            if (!Directory.Exists(path) && !File.Exists(path)) continue;
            var target = new Target(path, name, MinAgeDays: days);
            var (files, bytes) = Engine.Measure(path, target, DateTime.UtcNow.AddDays(-days));
            var hidden = bytes == 0 && id is "temp" or "systemtemp";
            if (bytes > 0 || hidden)
                yield return new(Category.Windows, name, path, target, default, files, bytes, id, hidden ? "Boyutu yönetici izni olmadan görünmez" : null);
        }
        yield return new(Category.Windows, "Eski güncelleme parçaları", Path.Combine(Windows, "WinSxS"), null, default, 0, 0, Components,
            "Boyutu silinince belli olur", new(RiskLevel.Caution, "5-20 dakika", "Windows'un kendi temizliği. Uzun sürer, bitene kadar bilgisayarı kapatma."));
    }

    public static async Task<long?> RunAsync(IEnumerable<string> ids)
    {
        var drive = new DriveInfo(Path.GetPathRoot(Windows)!);
        var before = drive.AvailableFreeSpace;
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        info.ArgumentList.Add(Flag);
        foreach (var id in ids) info.ArgumentList.Add(id);
        try
        {
            using var p = Process.Start(info)!;
            await p.WaitForExitAsync();
        }
        catch (Win32Exception) { return null; }
        return Math.Max(0, drive.AvailableFreeSpace - before);
    }

    public static int? TryRunElevated(string[] args)
    {
        if (args.Length == 0 || args[0] != Flag) return null;
        foreach (var (_, name, path, days) in Places.Where(p => args.Contains(p.Id)))
        {
            try { Engine.Clean(new(Category.Temp, name, path, new(path, name, MinAgeDays: days), DateTime.UtcNow.AddDays(-days), 0, 0)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if (args.Contains(Components))
        {
            using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "Dism.exe"), "/Online /Cleanup-Image /StartComponentCleanup /NoRestart")
            { UseShellExecute = false, CreateNoWindow = true });
            p?.WaitForExit();
        }
        return 0;
    }
}
