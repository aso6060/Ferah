using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.IO.Enumeration;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Ferah;

public sealed class ShownSize : INotifyPropertyChanged
{
    public long Bytes { get; private set; }
    public string Text { get; private set; } = "";
    public long Extra { get; set; }
    public string? Place { get; private set; }
    public string Drive => Place is { Length: > 2 } p && p[1] == ':' ? p[..2].ToUpperInvariant() : "";
    public void SetPlace(string? place)
    {
        Place = place;
        PropertyChanged?.Invoke(this, new(nameof(Place)));
        PropertyChanged?.Invoke(this, new(nameof(Drive)));
    }
    public event PropertyChangedEventHandler? PropertyChanged;

    public void Set(long bytes, string? text = null)
    {
        Bytes = bytes;
        Text = text ?? Ferah.Text.Size(bytes);
        PropertyChanged?.Invoke(this, new(nameof(Text)));
    }
}

public static partial class ProgramSize
{
    public const string Measuring = "Ölçülüyor…", Unknown = "Bilinmiyor", Empty = "Dosyası yok";

    const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    [GeneratedRegex(@"steam://uninstall/(\d+)", O)] private static partial Regex SteamId();
    [GeneratedRegex("\"(\\w+)\"\\s+\"([^\"]*)\"")] private static partial Regex Pair();
    [GeneratedRegex(@"[a-z]:\\[^""]+", O)] private static partial Regex AnyPath();
    [GeneratedRegex(@"^(un)?install(er)?$|^setup$", O)] private static partial Regex SetupFolder();

    public static bool IsWebApp(ProgramEntry p) => p.UninstallCommand.Contains("--uninstall-app-id=", StringComparison.OrdinalIgnoreCase);

    public static void Locate(IEnumerable<ProgramEntry> programs, Action<ProgramEntry, string> found)
    {
        var steam = SteamLibraries();
        foreach (var p in programs)
            try { if (Where(p, steam) is { } place) found(p, place); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
    }

    static string? Where(ProgramEntry p, List<string> steam)
    {
        if (p.Gone) return null;
        if (SteamId().Match(p.UninstallCommand) is { Success: true } game) return Steam(steam, game.Groups[1].Value);
        if (IsWebApp(p)) return Path.GetDirectoryName(p.Icon) is { } site && Directory.Exists(site) ? site : null;
        if (p.StorePackage is not null) return XboxFolder(p) ?? (Directory.Exists(p.Folder) ? p.Folder : null);
        if (p.UninstallCommand.Contains(@"\.cargo\bin\", StringComparison.OrdinalIgnoreCase)) return Path.Combine(Special(Environment.SpecialFolder.UserProfile), ".cargo") is var cargo && Directory.Exists(cargo) ? cargo : null;
        return FolderOf(p) ?? ByName(p) ?? (Directory.Exists(p.Folder) ? p.Folder : FileIn().Match(p.UninstallCommand) is { Success: true } file && File.Exists(file.Value) ? file.Value : null);
    }

    static string? XboxFolder(ProgramEntry p)
    {
        var name = string.Concat(p.Name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '-' : c));
        return DiskScan.FixedDrives().Select(d => Path.Combine(d, "XboxGames", name)).FirstOrDefault(Directory.Exists);
    }

    static string Special(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

    static readonly HashSet<string> Common = new(new[]
    {
        Special(Environment.SpecialFolder.ProgramFiles), Special(Environment.SpecialFolder.ProgramFilesX86), Special(Environment.SpecialFolder.CommonProgramFiles), Special(Environment.SpecialFolder.CommonProgramFilesX86),
        Special(Environment.SpecialFolder.CommonApplicationData), Special(Environment.SpecialFolder.LocalApplicationData), Special(Environment.SpecialFolder.ApplicationData), Special(Environment.SpecialFolder.UserProfile),
        Special(Environment.SpecialFolder.DesktopDirectory), Special(Environment.SpecialFolder.MyDocuments), Path.Combine(Special(Environment.SpecialFolder.UserProfile), "Downloads"),
        Path.Combine(Special(Environment.SpecialFolder.LocalApplicationData), "Programs")
    }.Where(p => p.Length > 0), StringComparer.OrdinalIgnoreCase);

    public static void Fill(IReadOnlyList<ProgramEntry> programs, IEnumerable<ProgramEntry> all, Action<ProgramEntry, long?, long> found, Action<bool> ready)
    {
        var steam = SteamLibraries();
        var folders = all.Where(p => !p.Gone).Select(FolderOf).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var cache = SizeCache.Load();
        var measured = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        bool last = true, unknown = false, missing = false, game = false;
        var refresh = TimeSpan.FromSeconds(3);
        var saved = Stopwatch.StartNew();
        Pass();
        ready(missing);
        last = false;
        Pass();
        cache.Save();

        void Pass()
        {
            foreach (var p in programs.OrderBy(p => p.Bytes > 0 ? 1 : 0))
            {
                long? size = null;
                long extra = 0;
                unknown = false;
                game = p.IsGame;
                try
                {
                    if (p.Bytes > 0)
                    {
                        var real = Own(p.Folder) is { } folder ? Sized(folder) : 0;
                        size = p.IsGame && real > 0 ? real : Math.Max(p.Bytes, real);
                    }
                    else size = Find(p);
                    if (p.IsGame && size > 0 && Where(p, steam) is { } place) size += extra = Outside(p, place).Sum(Sized);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException) { }
                missing |= unknown;
                if (!unknown) found(p, size ?? (p.Bytes > 0 ? p.Bytes : null), extra);
            }
        }

        long Sized(string folder)
        {
            if (last)
            {
                if (cache.LastFolder(folder) is { } before) return before.Bytes;
                unknown = true;
                return 0;
            }
            if (measured.TryGetValue(folder, out var size)) return size;
            var stamp = Stamp(folder);
            var known = cache.LastFolder(folder);
            if (known is not null && Reuse(known, stamp)) return measured[folder] = known.Bytes;
            var time = Stopwatch.StartNew();
            (var files, size) = Measure(folder, folders);
            if (known is not null && known.Stamp == stamp) refresh -= time.Elapsed;
            measured[folder] = size;
            cache.SetFolder(folder, files, size, stamp);
            if (saved.Elapsed.TotalSeconds > 10) { cache.Save(); saved.Restart(); }
            return size;
        }

        bool Reuse(SizeCache.Entry known, long stamp)
        {
            var age = DateTime.UtcNow - known.Time;
            if (game && known.Files < 5000) return false;
            if (known.Stamp != stamp) return known.Files > 50000 && age.TotalDays < 1;
            return age.TotalDays < 14 || refresh <= TimeSpan.Zero;
        }

        long? Find(ProgramEntry p)
        {
            if (SteamId().Match(p.UninstallCommand) is { Success: true } game)
                return Steam(steam, game.Groups[1].Value) is { } at ? Sized(at) : Directory.Exists(Path.GetPathRoot(p.Folder)) ? 0 : null;
            if (IsWebApp(p)) return Path.GetDirectoryName(p.Icon) is { } site && Directory.Exists(site) ? Sized(site) : 0;
            if (p.StorePackage is not null) return Store(p);
            if (p.UninstallCommand.Contains(@"\.cargo\bin\", StringComparison.OrdinalIgnoreCase))
                return new[] { ".cargo", ".rustup" }.Select(n => Path.Combine(Special(Environment.SpecialFolder.UserProfile), n)).Where(Directory.Exists).Sum(Sized);

            if (FolderOf(p) is { } folder && Sized(folder) is > 0 and var size) return size;
            if (ByName(p) is { } named && Sized(named) is > 0 and var other) return other;
            if (p.Folder is { } package && package.Contains(DriverPackages, StringComparison.OrdinalIgnoreCase) && Directory.Exists(package)) return Sized(package) + Drivers(package);
            if (Guid.TryParse(p.Key, out _) && Msi(p.Key) is > 0 and var msi) return msi;
            if (FileIn().Match(p.UninstallCommand) is { Success: true } file && File.Exists(file.Value))
                return file.Value.Contains(@"\Package Cache\", StringComparison.OrdinalIgnoreCase) ? Sized(Path.GetDirectoryName(file.Value)!) : new FileInfo(file.Value).Length;
            return ExeIn().Match(p.UninstallCommand) is { Success: true } exe && Directory.Exists(Path.GetPathRoot(exe.Value)) && !File.Exists(exe.Value) ? 0 : null;
        }

        long Drivers(string package)
        {
            var store = Path.Combine(Special(Environment.SpecialFolder.System), @"DriverStore\FileRepository");
            return Directory.EnumerateFiles(package, "*.inf", SearchOption.AllDirectories).Select(Path.GetFileName).Distinct(StringComparer.OrdinalIgnoreCase)
                .Sum(inf => Directory.EnumerateDirectories(store, inf + "_*").Select(Sized).DefaultIfEmpty().Max());
        }

        long? Store(ProgramEntry p)
        {
            long size = Directory.Exists(p.Folder) ? Sized(p.Folder) : 0;
            if (XboxFolder(p) is { } game) size = Math.Max(size, Sized(game));
            return size > 0 || string.IsNullOrEmpty(p.Folder) ? size : null;
        }
    }

    static IEnumerable<string> Outside(ProgramEntry p, string place)
    {
        if (!Directory.Exists(place)) return [];
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var local = Special(Environment.SpecialFolder.LocalApplicationData);
        foreach (var dir in Directory.EnumerateDirectories(place, "*", new EnumerationOptions { IgnoreInaccessible = true }))
        {
            var name = Path.GetFileName(dir);
            if (Directory.Exists(Path.Combine(dir, "Binaries")) && Directory.Exists(Path.Combine(dir, "Content")) && Directory.Exists(Path.Combine(local, name, "Saved"))) found.Add(Path.Combine(local, name));
            if (name.EndsWith("_Data", StringComparison.OrdinalIgnoreCase) && File.Exists(Path.Combine(dir, "app.info")) && File.ReadAllLines(Path.Combine(dir, "app.info")) is [{ Length: > 0 } maker, { Length: > 0 } game, ..]
                && maker.Trim('.', ' ').Length > 0 && game.Trim('.', ' ').Length > 0) found.Add(Path.Combine(Special(Environment.SpecialFolder.UserProfile), @"AppData\LocalLow", maker.Trim(), game.Trim()));
        }
        if (SteamId().Match(p.UninstallCommand) is { Success: true } id && Path.GetDirectoryName(Path.GetDirectoryName(place)) is { } apps) found.Add(Path.Combine(apps, @"workshop\content", id.Groups[1].Value));
        return found.Where(Directory.Exists);
    }

    const string DriverPackages = @"\NVIDIA Corporation\Installer2\";
    [GeneratedRegex(@"[a-z]:\\[^""<>|]+?\.(exe|sdb)(?=$|[""\s])", O)] private static partial Regex FileIn();
    [GeneratedRegex(@"(?<=^""?)[a-z]:\\[^""]+?\.exe", O)] private static partial Regex ExeIn();
    [GeneratedRegex(@"[\s(-]*\bv?\d+(\.\d+)+.*$", O)] private static partial Regex Version();

    static string Plain(string s) => new([.. s.Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant)]);

    static string? ByName(ProgramEntry p)
    {
        var name = Plain(Version().Replace(p.Name, ""));
        var maker = Plain(p.Publisher);
        if (name.Length < 4) return null;
        var options = new EnumerationOptions { IgnoreInaccessible = true };
        foreach (var root in new[] { Environment.SpecialFolder.ProgramFiles, Environment.SpecialFolder.ProgramFilesX86, Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolder.ApplicationData }.Select(Special)
            .Append(Path.Combine(Special(Environment.SpecialFolder.LocalApplicationData), "Programs")).Where(Directory.Exists))
            foreach (var dir in Directory.EnumerateDirectories(root, "*", options))
            {
                var folder = Plain(Path.GetFileName(dir));
                if (folder == name && Own(dir) is { } own) return own;
                if (maker.Length >= 3 && folder.Length >= 3 && (maker.StartsWith(folder) || folder.StartsWith(maker)) && Directory.EnumerateDirectories(dir, "*", options).FirstOrDefault(d => Plain(Path.GetFileName(d)) == name) is { } inner) return Own(inner);
            }
        return null;
    }

    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern int MsiGetProductInfoW(string product, string property, StringBuilder value, ref int length);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern int MsiOpenDatabaseW(string path, IntPtr readOnly, out uint database);
    [DllImport("msi.dll", CharSet = CharSet.Unicode)] static extern int MsiDatabaseOpenViewW(uint database, string query, out uint view);
    [DllImport("msi.dll")] static extern int MsiViewExecute(uint view, uint record);
    [DllImport("msi.dll")] static extern int MsiViewFetch(uint view, out uint record);
    [DllImport("msi.dll")] static extern int MsiRecordGetInteger(uint record, uint field);
    [DllImport("msi.dll")] static extern int MsiCloseHandle(uint handle);

    static long Msi(string product)
    {
        var path = new StringBuilder(1024);
        var length = path.Capacity;
        if (MsiGetProductInfoW(product, "LocalPackage", path, ref length) != 0 || !File.Exists(path.ToString())) return 0;
        var package = new FileInfo(path.ToString()).Length;
        if (MsiOpenDatabaseW(path.ToString(), 0, out var database) != 0) return package;
        long size = 0;
        if (MsiDatabaseOpenViewW(database, "SELECT `FileSize` FROM `File`", out var view) == 0)
        {
            if (MsiViewExecute(view, 0) == 0)
                while (MsiViewFetch(view, out var record) == 0)
                {
                    size += Math.Max(0, MsiRecordGetInteger(record, 1));
                    MsiCloseHandle(record);
                }
            MsiCloseHandle(view);
        }
        MsiCloseHandle(database);
        return size > 0 ? size : package;
    }

    internal static List<string> SteamLibraries()
    {
        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
            if (key?.GetValue("SteamPath") is not string steam) return [];
            steam = Path.GetFullPath(steam);
            var list = Pair().Matches(File.ReadAllText(Path.Combine(steam, @"steamapps\libraryfolders.vdf"))).Where(m => m.Groups[1].Value == "path").Select(m => m.Groups[2].Value.Replace(@"\\", @"\"));
            return [.. list.Prepend(steam).Distinct(StringComparer.OrdinalIgnoreCase)];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return []; }
    }

    static string? Steam(List<string> libraries, string id)
    {
        foreach (var library in libraries)
        {
            var manifest = Path.Combine(library, "steamapps", $"appmanifest_{id}.acf");
            if (!File.Exists(manifest)) continue;
            var name = Pair().Matches(File.ReadAllText(manifest)).FirstOrDefault(m => m.Groups[1].Value == "installdir")?.Groups[2].Value;
            if (string.IsNullOrEmpty(name)) continue;
            var folder = Path.Combine(library, @"steamapps\common", name);
            if (Directory.Exists(folder)) return folder;
        }
        return null;
    }

    static string? FolderOf(ProgramEntry p)
    {
        if (IsWebApp(p) || SteamId().IsMatch(p.UninstallCommand)) return Own(p.Folder);
        if (Own(p.Folder) is { } registered) return registered;
        if (p.StorePackage is not null) return null;
        if ((Programs.Parse(p.UninstallCommand) ?? (ExeIn().Match(p.UninstallCommand) is { Success: true } lost ? (lost.Value, "") : null)) is not { } command) return null;
        if (Path.IsPathRooted(command.File) && Own(Path.GetDirectoryName(command.File)) is { } near) return near;
        return AnyPath().Match(command.Args) is { Success: true } inside && Own(Path.GetDirectoryName(inside.Value.Trim())) is { } other ? other
            : p.Icon is { } icon && Path.IsPathRooted(icon) ? Own(Path.GetDirectoryName(icon)) : null;
    }

    static string? Own(string? folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) return null;
        try
        {
            folder = Path.GetFullPath(folder.Trim('"', ' ')).TrimEnd('\\');
            var sql = folder.IndexOf(@"\Setup Bootstrap\", StringComparison.OrdinalIgnoreCase);
            if (sql > 0) folder = Path.GetDirectoryName(folder[..sql])!;
            while (SetupFolder().IsMatch(Path.GetFileName(folder))) folder = Path.GetDirectoryName(folder)!;
            var windows = Special(Environment.SpecialFolder.Windows);
            return folder.Length <= 3 || Common.Contains(folder) || (folder + "\\").StartsWith(windows + "\\", StringComparison.OrdinalIgnoreCase)
                || folder.Contains(@"\Package Cache", StringComparison.OrdinalIgnoreCase) || (folder + "\\").Contains(DriverPackages, StringComparison.OrdinalIgnoreCase) || folder.EndsWith(@"\.cargo\bin", StringComparison.OrdinalIgnoreCase) || !Directory.Exists(folder) ? null : folder;
        }
        catch (Exception e) when (e is IOException or ArgumentException or NotSupportedException) { return null; }
    }

    static (int Files, long Bytes) Measure(string folder, HashSet<string> programs)
    {
        var sizes = new FileSystemEnumerable<long>(folder, (ref FileSystemEntry e) => e.Length, new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint })
        {
            ShouldIncludePredicate = (ref FileSystemEntry e) => !e.IsDirectory,
            ShouldRecursePredicate = (ref FileSystemEntry e) => !e.FileName.Equals("steamapps", StringComparison.OrdinalIgnoreCase) && !programs.Contains(e.ToFullPath())
        };
        int files = 0;
        long bytes = 0;
        foreach (var size in sizes) { files++; bytes += size; }
        return (files, bytes);
    }

    static long Stamp(string folder)
    {
        var stamp = 17L;
        void Add(DateTime time, long size = 0) { unchecked { stamp = (stamp * 31 + time.Ticks) * 31 + size; } }
        try
        {
            var top = new DirectoryInfo(folder);
            Add(top.LastWriteTimeUtc);
            var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
            var budget = 200;
            foreach (var e in top.EnumerateFileSystemInfos("*", options))
                if (e is DirectoryInfo d)
                {
                    Add(d.LastWriteTimeUtc);
                    if (budget-- > 0) foreach (var inner in d.EnumerateDirectories("*", options).Take(100)) Add(inner.LastWriteTimeUtc);
                }
                else if (e is FileInfo f && f.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase)) Add(f.LastWriteTimeUtc, f.Length);
            if (top.Parent is { Name: "common", Parent: { Name: "steamapps" } apps })
                foreach (var file in apps.EnumerateFiles("appmanifest_*.acf"))
                {
                    var pairs = Pair().Matches(File.ReadAllText(file.FullName));
                    if (!pairs.Any(m => m.Groups[1].Value == "installdir" && m.Groups[2].Value.Equals(top.Name, StringComparison.OrdinalIgnoreCase))) continue;
                    foreach (var m in pairs.Where(m => m.Groups[1].Value is "buildid" or "SizeOnDisk"))
                        if (long.TryParse(m.Groups[2].Value, out var number)) Add(default, number);
                }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return stamp;
    }
}
