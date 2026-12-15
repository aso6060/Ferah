using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace Ferah;

public enum Category { Temp, Browser, App, Game, Project, Windows, Bin }

public enum GameAge { Any, Old, Recent }

public sealed record Target(string Path, string Label, string? Process = null, string? App = null, int MinAgeDays = 0, bool Split = false,
    string? Pattern = null, bool TopOnly = false, string? Note = null, string? Keep = null,
    Category Group = Category.Project, GameAge Age = GameAge.Any, Verdict? Warn = null);

public sealed class CleanItem(Category category, string name, string path, Target? target, DateTime cutoff, int files, long bytes,
    string? admin = null, string? note = null, Verdict? warn = null) : INotifyPropertyChanged
{
    public Category Category => category;
    public string Name => name;
    public string Path => path;
    public Target? Target => target;
    public DateTime Cutoff => cutoff;
    public string Location => category == Category.Bin ? target!.Path : path;
    public long Bytes => bytes;
    public string? Admin => admin;
    public Verdict? Warn => warn;
    public int Files => files;
    public string? Note => note;

    bool _selected = category is (Category.Temp or Category.Browser or Category.App) && warn is null;
    public bool Selected
    {
        get => _selected;
        set { if (_selected != value) { _selected = value; PropertyChanged?.Invoke(this, new(nameof(Selected))); } }
    }
    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record ScanResult(List<CleanItem> Items, string[] OpenApps);

public static class Text
{
    // asobaba
    public static string Size(long bytes) => bytes switch
    {
        >= 1L << 30 => $"{bytes / (double)(1L << 30):0.0} GB",
        >= 1L << 20 => $"{bytes / (double)(1L << 20):0} MB",
        > 0 => $"{Math.Max(1, bytes >> 10)} KB",
        _ => "0 MB"
    };
}

public sealed partial class Engine(string local, string roaming, string? home = null)
{
    static readonly EnumerationOptions Deep = new() { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
    static readonly EnumerationOptions Top = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    public ScanResult Scan(Category category) => category switch
    {
        Category.Bin => ScanBin(),
        Category.Temp => Scan(category, [new(Path.Combine(local, "Temp"), "Programların geçici dosyaları", MinAgeDays: 2, Split: true), .. Rules('T')]),
        Category.Browser => Scan(category, Browsers()),
        _ => ScanApps()
    };

    public Dictionary<Category, ScanResult> ScanSlow(bool fresh = false)
    {
        var cache = home is null ? null : SizeCache.Load();
        if (fresh) cache?.Clear();
        var found = ProjectJunk.Find(DiskScan.FixedDrives(), cache);
        Target[] Of(char rules, Category group) => [.. Rules(rules), .. found.Where(t => t.Group == group)];
        var result = new Dictionary<Category, ScanResult>
        {
            [Category.Game] = Scan(Category.Game, [.. Of('G', Category.Game).SelectMany(ByAge)], cache),
            [Category.Project] = Scan(Category.Project, Of('D', Category.Project), cache),
            [Category.Windows] = Scan(Category.Windows, Of('W', Category.Windows), cache)
        };
        cache?.Save();
        if (home is not null) result[Category.Windows].Items.AddRange(DeepClean.Scan());
        return result;
    }

    const int OldGameDays = 30;

    static IEnumerable<Target> ByAge(Target t) =>
    [
        t with { Label = "Eski oyun önbelleği", Age = GameAge.Old, MinAgeDays = OldGameDays, Note = "30 gündür değişmeyen dosyalar" },
        t with { Label = "Yeni oyun önbelleği", Age = GameAge.Recent, MinAgeDays = OldGameDays, Note = "Son 30 günde oynadığın oyunlar",
            Warn = new(RiskLevel.Caution, "Önerilmez", "Silersen bu oyunlar bir süre takılır, yer de kısa sürede yeniden dolar.") }
    ];

    Target[] Rules(char group)
    {
        using var reader = new StreamReader(typeof(Engine).Assembly.GetManifestResourceStream("rules.tsv")!);
        var list = new List<Target>();
        while (reader.ReadLine() is { } line)
        {
            if (line.Length == 0 || line[0] != group) continue;
            var f = line.Split('\t');
            var root = f[5] switch
            {
                "L" => local,
                "R" => roaming,
                _ when home is null => null,
                "H" => home,
                "P" => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                "X" => Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                "S" => Path.GetPathRoot(Environment.SystemDirectory),
                _ => null
            };
            if (root is null) continue;
            var path = Path.Combine(root, f[6]);
            var process = f[3].Length > 0 ? f[3] : null;
            if (f[4].Length == 0) Add(path, group == 'A' ? $"{f[1]} · {Path.GetFileName(path)}" : f[1]);
            else foreach (var dir in SubDirs(path)) Add(Path.Combine(dir, f[4]), $"{f[1]} · {Path.GetFileName(dir)}");

            void Add(string p, string label) => list.Add(new(p, label.Replace("Cache_Data", "Cache"), process, process is null ? null : f[1], int.Parse(f[2])));
        }
        return [.. list];
    }

    const long MinExtra = 1 << 20;

    ScanResult ScanApps()
    {
        var known = Rules('A');
        var result = Scan(Category.App, known);
        var extra = Scan(Category.App, Winapp2([.. known, .. Rules('D'), .. Rules('G'), .. Rules('W'), .. Rules('T'), .. Browsers()]));
        result.Items.AddRange(extra.Items.Where(i => i.Bytes >= MinExtra));
        return result;
    }

    Target[] Winapp2(Target[] known)
    {
        static string Plain(string s) => new([.. s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);
        static bool Inside(string path, string root) => (path + "\\").StartsWith(root + "\\", StringComparison.OrdinalIgnoreCase);
        var running = new HashSet<string>();
        foreach (var p in Process.GetProcesses()) { running.Add(Plain(p.ProcessName)); p.Dispose(); }

        var list = new List<Target>();
        using var reader = new StreamReader(typeof(Engine).Assembly.GetManifestResourceStream("winapp2.tsv")!);
        while (reader.ReadLine() is { } line)
        {
            var f = line.Split('\t');
            if (f.Length < 9) continue;
            var root = f[5] switch
            {
                "L" => local,
                "R" => roaming,
                _ when home is null => null,
                "W" => Path.Combine(home, @"AppData\LocalLow"),
                "H" => home,
                "P" => Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
                _ => null
            };
            var parts = f[6].Split('\\');
            if (root is null || running.Contains(Plain(f[1])) || parts.Any(p => running.Contains(Plain(p)))) continue;
            IEnumerable<string> dirs = [root];
            foreach (var part in parts)
                dirs = dirs.SelectMany(d => part.Contains('*')
                    ? Directory.EnumerateDirectories(d, part, Top)
                    : IsRealDirectory(Path.Combine(d, part)) ? [Path.Combine(d, part)] : []).ToArray();
            var all = f[7] == "*";
            foreach (var dir in dirs)
            {
                if (known.Any(k => Inside(dir, k.Path) || all && Inside(k.Path, dir)) || list.Any(t => t.Path.Equals(dir, StringComparison.OrdinalIgnoreCase) || t.Pattern is null && !t.TopOnly && Inside(dir, t.Path))) continue;
                list.Add(new(dir, $"{f[1]} · {(all ? Path.GetFileName(dir) : "kayıtlar")}", MinAgeDays: int.Parse(f[2]), Pattern: all ? null : f[7], TopOnly: f[8] != "R"));
            }
        }
        return [.. list];
    }

    [GeneratedRegex(@"^\d+\.log$", RegexOptions.IgnoreCase)]
    private static partial Regex DatabaseLog();

    static bool Matches(FileInfo f, string pattern) =>
        !DatabaseLog().IsMatch(f.Name) && pattern.Split(';').Any(p => FileSystemName.MatchesSimpleExpression(p, f.Name));

    Target[] Browsers()
    {
        var list = new List<Target>();
        Chromium(@"Google\Chrome\User Data", "chrome", "Chrome");
        Chromium(@"Microsoft\Edge\User Data", "msedge", "Edge");
        Chromium(@"BraveSoftware\Brave-Browser\User Data", "brave", "Brave");
        Chromium(@"Vivaldi\User Data", "vivaldi", "Vivaldi");
        Chromium(@"Opera Software\Opera Stable", "opera", "Opera");
        Chromium(@"Opera Software\Opera GX Stable", "opera", "Opera GX");
        foreach (var profile in SubDirs(Path.Combine(local, @"Mozilla\Firefox\Profiles")))
            list.Add(new(Path.Combine(profile, "cache2"), "Firefox · " + Path.GetFileName(profile), "firefox", "Firefox"));
        return [.. list];

        void Chromium(string root, string process, string app)
        {
            var full = Path.Combine(local, root);
            foreach (var dir in SubDirs(full).Prepend(full))
                foreach (var cache in new[] { "Cache", "Code Cache", "GPUCache" })
                {
                    var path = Path.Combine(dir, cache);
                    if (Directory.Exists(path)) list.Add(new(path, dir == full ? $"{app} · {cache}" : $"{app} · {Path.GetFileName(dir)} · {cache}", process, app));
                }
        }
    }

    public static ScanResult Scan(Category category, Target[] targets, SizeCache? cache = null)
    {
        var existing = targets.Where(t => IsRealDirectory(t.Path)).ToArray();
        var running = existing.Select(t => t.Process).OfType<string>().Distinct().Where(IsRunning).ToHashSet();
        var items = new List<CleanItem>();
        foreach (var t in existing)
        {
            if (t.Process is not null && running.Contains(t.Process)) continue;
            var cutoff = DateTime.UtcNow.AddDays(-t.MinAgeDays);
            if (!t.Split) { Add(t.Label, t.Path, t, cutoff); continue; }
            foreach (var entry in new DirectoryInfo(t.Path).EnumerateFileSystemInfos("*", Top))
                Add(t.Label, entry.FullName, t, cutoff);
        }
        return new(items, existing.Where(t => t.Process is not null && running.Contains(t.Process)).Select(t => t.App!).Distinct().ToArray());

        void Add(string name, string path, Target t, DateTime cutoff)
        {
            var (files, bytes) = cache?.Measure(path, t, cutoff) ?? Measure(path, t, cutoff);
            if (bytes > 0) items.Add(new(category, name, path, t, cutoff, files, bytes, note: t.Note, warn: t.Warn));
        }
    }

    public static (int Files, long Bytes) Measure(string path, Target t, DateTime cutoff)
    {
        int files = 0; long bytes = 0;
        foreach (var f in Files(path, t, cutoff)) { files++; bytes += Length(f); }
        return (files, bytes);
    }

    public static long Clean(CleanItem item, Action<long>? deleted = null)
    {
        if (item.Category == Category.Bin) return EmptyBin(item.Target!.Path);
        var t = item.Target!;
        if (t.Process is not null && IsRunning(t.Process)) return 0;
        SizeCache.Forget(item.Path);
        long total = 0;
        foreach (var f in Files(item.Path, t, item.Cutoff))
        {
            try
            {
                var size = Length(f);
                f.Delete();
                total += size;
                deleted?.Invoke(size);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        if (t.Split && IsRealDirectory(item.Path)) DeleteEmptyDirs(item.Path, item.Cutoff);
        return total;
    }

    static IEnumerable<FileInfo> Files(string path, Target t, DateTime cutoff)
    {
        if (t.Age != GameAge.Any) return IsRealDirectory(path) ? GameFiles(path, t.Age, cutoff) : [];
        bool Old(FileInfo f) => t.MinAgeDays == 0 || (f.LastWriteTimeUtc < cutoff && f.CreationTimeUtc < cutoff);
        var kept = t.Keep is null ? null : Path.Combine(path, t.Keep) + "\\";
        if (IsRealDirectory(path)) return new DirectoryInfo(path).EnumerateFiles("*", t.TopOnly ? Top : Deep).Where(f => Old(f) && (kept is null || !f.FullName.StartsWith(kept, StringComparison.OrdinalIgnoreCase)) && (t.Pattern is null || Matches(f, t.Pattern)));
        var file = new FileInfo(path);
        return file.Exists && !file.Attributes.HasFlag(FileAttributes.ReparsePoint) && Old(file) ? [file] : [];
    }

    static IEnumerable<FileInfo> GameFiles(string path, GameAge age, DateTime cutoff)
    {
        string Game(FileInfo f)
        {
            var inner = Path.GetRelativePath(path, f.FullName).Split('\\');
            if (inner.Length > 1) return inner[0];
            var name = Path.GetFileNameWithoutExtension(f.Name);
            return name.Length == 16 && name.All(char.IsAsciiHexDigit) ? name[8..] : name;
        }
        return new DirectoryInfo(path).EnumerateFiles("*", Deep).GroupBy(Game, StringComparer.OrdinalIgnoreCase)
            .Where(g => g.Max(f => f.LastWriteTimeUtc > f.CreationTimeUtc ? f.LastWriteTimeUtc : f.CreationTimeUtc) < cutoff == (age == GameAge.Old)).SelectMany(g => g);
    }

    static bool IsRunning(string name)
    {
        var found = Process.GetProcessesByName(name);
        foreach (var p in found) p.Dispose();
        return found.Length > 0;
    }

    static bool IsRealDirectory(string path)
    {
        var d = new DirectoryInfo(path);
        return d.Exists && !d.Attributes.HasFlag(FileAttributes.ReparsePoint);
    }

    static IEnumerable<string> SubDirs(string path) => IsRealDirectory(path) ? Directory.EnumerateDirectories(path, "*", Top) : [];

    static long Length(FileInfo f)
    {
        try { return f.Length; } catch (IOException) { return 0; }
    }

    static void DeleteEmptyDirs(string root, DateTime cutoff)
    {
        var dirs = new DirectoryInfo(root).EnumerateDirectories("*", Deep).Append(new DirectoryInfo(root))
            .Where(d => d.CreationTimeUtc < cutoff).Select(d => d.FullName).OrderByDescending(d => d.Length).ToList();
        foreach (var d in dirs)
        {
            try { if (!Directory.EnumerateFileSystemEntries(d).Any()) Directory.Delete(d); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BinInfo { public int Size; public long Bytes; public long Items; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHQueryRecycleBin(string? root, ref BinInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    static extern int SHEmptyRecycleBin(IntPtr hwnd, string? root, uint flags);

    static BinInfo QueryBin(string root)
    {
        var info = new BinInfo { Size = Marshal.SizeOf<BinInfo>() };
        return SHQueryRecycleBin(root, ref info) == 0 ? info : default;
    }

    static ScanResult ScanBin()
    {
        var items = new List<CleanItem>();
        foreach (var drive in DiskScan.FixedDrives())
        {
            var bin = QueryBin(drive);
            if (bin.Bytes > 0)
                items.Add(new(Category.Bin, $"{drive.TrimEnd('\\')} diskindeki kutu", "shell:RecycleBinFolder", new(drive, ""), default, (int)bin.Items, bin.Bytes));
        }
        return new(items, []);
    }

    static long EmptyBin(string root)
    {
        var before = QueryBin(root).Bytes;
        if (before == 0) return 0;
        SHEmptyRecycleBin(IntPtr.Zero, root, 7);
        return Math.Max(0, before - QueryBin(root).Bytes);
    }
}
