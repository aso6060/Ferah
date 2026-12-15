using System.IO;
using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Ferah;

public static partial class Downloads
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, PreserveSig = false)]
    static extern string SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token);

    public static string? Folder()
    {
        try
        {
            var path = SHGetKnownFolderPath(new Guid("374DE290-123F-4565-9164-39C4925E467B"), 0, IntPtr.Zero);
            return Directory.Exists(path) ? path.TrimEnd('\\') : null;
        }
        catch (Exception e) when (e is COMException or IOException) { return null; }
    }

    static readonly EnumerationOptions Top = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint };
    static readonly EnumerationOptions Deep = new() { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint };

    static readonly HashSet<string> Unfinished = new(StringComparer.OrdinalIgnoreCase) { ".crdownload", ".part", ".partial", ".opdownload", ".download", ".tmp" };
    static readonly HashSet<string> Setups = new(StringComparer.OrdinalIgnoreCase) { ".exe", ".msi", ".msix", ".appx", ".msixbundle", ".appxbundle" };

    [GeneratedRegex(@"setup|(?<!un)install|kurulum|redist|whql|self-extract|package launcher", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SetupName();

    static bool IsSetup(string path)
    {
        if (SetupName().IsMatch(Path.GetFileName(path))) return true;
        var used = DiskScan.AccessTime(path);
        try
        {
            var v = System.Diagnostics.FileVersionInfo.GetVersionInfo(path);
            return SetupName().IsMatch($"{v.FileDescription}\n{v.OriginalFilename}\n{v.InternalName}\n{v.Comments}");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
        finally { if (used is { } time) DiskScan.RestoreAccessTime(path, time); }
    }

    public static List<FileRow> List(string root, IEnumerable<string> installFolders, Action<int>? seen, CancellationToken cancel)
    {
        var installed = installFolders.Select(Slash).Where(p => p.Length > 4).ToList();
        var rows = new List<FileRow>();
        foreach (var entry in new DirectoryInfo(root).EnumerateFileSystemInfos("*", Top))
        {
            cancel.ThrowIfCancellationRequested();
            var row = entry is FileInfo f ? OfFile(f) : OfFolder(entry.FullName, installed, cancel);
            if (row is not null) rows.Add(row);
            seen?.Invoke(1);
        }
        return rows;
    }

    static string Slash(string path) => path.Trim('"', ' ').TrimEnd('\\') + "\\";

    static FileRow? OfFile(FileInfo f)
    {
        if (DiskScan.OnlyOnline(f.Attributes)) return null;
        var days = (DateTime.UtcNow - (f.CreationTimeUtc > f.LastWriteTimeUtc ? f.CreationTimeUtc : f.LastWriteTimeUtc)).TotalDays;
        var setup = Setups.Contains(f.Extension);
        var kind = DiskScan.KindOf(f.Extension);
        Func<bool>? proof = null;
        string what;
        Verdict risk;
        if (Unfinished.Contains(f.Extension))
            (what, risk) = days > 7 ? ("Yarım kalmış indirme", Verdict.Safe("Yarım kalmış indirme. Bu hâliyle açılmaz."))
                : ("Süren indirme olabilir", Verdict.Caution("Tarayıcın bunu hâlâ indiriyor olabilir."));
        else if (setup && (IsSetup(f.FullName) || !f.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)))
            (what, risk) = days > 30 ? ("Eski kurulum dosyası", Verdict.Safe("Kurulumdan sonra gerekmez. Kurduğun program silinmez."))
                : ("Yeni kurulum dosyası", Verdict.Yours("Yeni indirmişsin. Kurduysan silebilirsin, program çalışmaya devam eder."));
        else if (setup)
            (what, risk) = ("Program dosyası", Verdict.Yours("Kurulum dosyası veya kurulmadan çalışan bir program. Hâlâ kullanıyorsan silme."));
        else if (f.Extension.Equals(".zip", StringComparison.OrdinalIgnoreCase) && Extracted(f.FullName) is { } place)
        {
            (what, risk) = ("Klasöre çıkarılmış arşiv", Verdict.Safe($"İçindekilerin hepsi \"{place}\" klasöründe zaten var."));
            proof = () => Extracted(f.FullName) is not null;
        }
        else
            (what, risk) = (kind switch { FileKind.Image => "Görsel", FileKind.Video => "Video", FileKind.Audio => "Ses", FileKind.Document => "Belge", FileKind.Archive => "Arşiv", _ => "Dosya" },
                Verdict.Yours("Kendi indirdiğin dosya. Gerekli mi, sen bilirsin."));
        return new(f.FullName, f.Length, f.CreationTimeUtc, f.LastWriteTimeUtc, f.LastAccessTimeUtc, setup ? FileKind.Archive : kind)
        { Risk = risk, Detail = $"{what} · {Date(days)}", Proof = proof };
    }

    static FileRow? OfFolder(string path, List<string> installed, CancellationToken cancel)
    {
        var inside = Slash(path);
        var (size, files, newest) = Measure(path, cancel);
        Verdict risk;
        if (installed.Any(p => p.StartsWith(inside, StringComparison.OrdinalIgnoreCase)))
            risk = Verdict.Stop("İçinde kurulu bir program çalışıyor. İstemiyorsan Program Kaldır sekmesinden kaldır.");
        else
        {
            bool empty = true, exe = false, dll = false, project = false;
            try
            {
                foreach (var e in new DirectoryInfo(path).EnumerateFileSystemInfos())
                {
                    empty = false;
                    exe |= e.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase);
                    dll |= e.Extension.Equals(".dll", StringComparison.OrdinalIgnoreCase);
                    project |= DiskScan.IsProject(e);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { empty = false; }
            risk = empty ? Verdict.Safe("Klasörün içi boş.")
                : project ? Verdict.Caution("İçinde bir proje var. Başka yerde yedeği yoksa silme.")
                : exe && dll ? Verdict.Caution("Buradan çalışan bir program veya oyun olabilir.")
                : Verdict.Yours("Kendi klasörün. Silmeden önce klasör düğmesiyle içine bak.");
        }
        var made = Directory.GetCreationTimeUtc(path);
        return new(path, size, made, newest, newest, FileKind.Other)
        { IsFolder = true, Files = files, Risk = risk, Detail = $"Klasör · {files:N0} dosya · {Date((DateTime.UtcNow - made).TotalDays)}" };
    }

    static string Date(double days) => days < 1 ? "bugün" : days < 31 ? $"{(int)days} gün önce" : days < 365 ? $"{(int)(days / 30.5)} ay önce" : $"{(int)(days / 365)} yıl önce";

    public static (long Size, int Files, DateTime Newest) Measure(string path, CancellationToken cancel = default)
    {
        long size = 0;
        var files = 0;
        var newest = DateTime.MinValue;
        try
        {
            foreach (var f in new DirectoryInfo(path).EnumerateFiles("*", Deep))
            {
                cancel.ThrowIfCancellationRequested();
                size += f.Length;
                files++;
                if (f.LastWriteTimeUtc > newest) newest = f.LastWriteTimeUtc;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return (size, files, newest);
    }

    static string? Extracted(string zip)
    {
        var used = DiskScan.AccessTime(zip);
        try
        {
            using var archive = ZipFile.OpenRead(zip);
            var files = archive.Entries.Where(e => e.Name.Length > 0).ToList();
            if (files.Count is 0 or > 50_000) return null;
            var root = Path.GetDirectoryName(zip)!;
            var own = Path.Combine(root, Path.GetFileNameWithoutExtension(zip));
            if (Directory.Exists(own) && All(own)) return Path.GetFileName(own);
            var tops = files.Select(e => e.FullName.Split('/', '\\')).ToList();
            return tops.All(t => t.Length > 1 && t[0] == tops[0][0]) && All(root) ? tops[0][0] : null;

            bool All(string folder) => files.All(e => new FileInfo(Path.Combine(folder, e.FullName)) is { Exists: true } f && f.Length == e.Length);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidDataException or ArgumentException or NotSupportedException) { return null; }
        finally { if (used is { } time) DiskScan.RestoreAccessTime(zip, time); }
    }
}
