using System.ComponentModel;
using System.IO;
using System.Security.Cryptography;
using System.Text.RegularExpressions;

namespace Ferah;

public enum FileKind { Image, Video, Audio, Document, Archive, Other }

public sealed class FileRow(string path, long size, DateTime created, DateTime written, DateTime accessed, FileKind kind) : INotifyPropertyChanged
{
    public string Path => path;
    public string? Title { get; init; }
    public string Name => Title ?? System.IO.Path.GetFileName(path);
    public string Folder => System.IO.Path.GetDirectoryName(path) ?? "";
    public long Size => size;
    public bool IsFolder { get; init; }
    public bool OnDisk { get; init; }
    public int Files { get; init; }
    public Func<bool>? Proof { get; init; }
    public DateTime Created => created;
    public DateTime Written => written;
    public DateTime Used => !ReadInBulk && accessed > Arrived ? accessed : Arrived;
    public DateTime Accessed => accessed;
    DateTime Arrived => written > created ? written : created;
    public bool ReadInBulk { get; set; }
    public FileKind Kind => kind;
    public Verdict? Risk { get; set; }
    public string SizeText => Text.Size(size);

    public List<FileRow>? Copies { get; set; }

    public string Hover => Risk is null ? path : $"{path}\n{Risk.Label}: {Risk.Why}";

    string _detail = "";
    public string Detail { get => _detail; set { _detail = value; Raise(nameof(Detail)); } }
    bool _shaded;
    public bool Shaded { get => _shaded; set { _shaded = value; Raise(nameof(Shaded)); } }
    bool _selected;
    public bool Selected { get => _selected; set { if (_selected != value) { _selected = value; Raise(nameof(Selected)); } } }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise(string name) => PropertyChanged?.Invoke(this, new(name));
}

public static partial class DiskScan
{
    const long MinSize = 100 * 1024;
    const FileAttributes Online = (FileAttributes)(0x1000 | 0x40000 | 0x400000);

    static readonly EnumerationOptions Options = new()
    {
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.Hidden | FileAttributes.System | FileAttributes.ReparsePoint
    };

    static readonly Dictionary<string, FileKind> Kinds = Map(
        (FileKind.Image, "jpg jpeg png gif webp bmp heic heif avif tif tiff psd raw cr2 cr3 nef arw dng"),
        (FileKind.Video, "mp4 mkv avi mov mpg mpeg wmv webm flv m4v m2ts vob 3gp"),
        (FileKind.Audio, "mp3 wav flac m4a ogg wma aac opus aiff"),
        (FileKind.Document, "pdf doc docx xls xlsx ppt pptx txt rtf odt csv epub"),
        (FileKind.Archive, "zip rar 7z tar gz iso img exe msi msix apk vhd vhdx vmdk ova"));

    static readonly HashSet<string> SkipNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Windows.old", "Program Files", "Program Files (x86)", "ProgramData", "PerfLogs", "Recovery", "inetpub", "WindowsApps", "WpSystem",
        "AppData", "node_modules", "steamapps", "SteamLibrary", "Epic Games", "Riot Games", "XboxGames", "GOG Games", "Battle.net", "technic", "curseforge", "Flashpoint", "ModifiableWindowsApps", "site-packages", "__pycache__"
    };

    static readonly HashSet<string> ProjectMarkers = new(StringComparer.OrdinalIgnoreCase)
    {
        ".git", "package.json", "ProjectSettings", "Cargo.toml", "pyproject.toml", "build.gradle", "pubspec.yaml", "project.godot", "steam_appid.txt", "Binaries", "Engine"
    };
    static readonly HashSet<string> ProjectExtensions = new(StringComparer.OrdinalIgnoreCase) { ".sln", ".slnx", ".csproj", ".uproject", ".vcxproj" };

    static Dictionary<string, FileKind> Map(params (FileKind Kind, string Extensions)[] all) =>
        all.SelectMany(a => a.Extensions.Split(' ').Select(e => ("." + e, a.Kind))).ToDictionary(p => p.Item1, p => p.Kind, StringComparer.OrdinalIgnoreCase);

    public static string[] FixedDrives() =>
        [.. DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name)];

    const int BulkReads = 25;

    public static void DiscountBulkReads(IEnumerable<FileRow> rows)
    {
        foreach (var minute in rows.GroupBy(r => r.Accessed.Ticks / TimeSpan.TicksPerMinute))
        {
            var bulk = minute.Count() >= BulkReads;
            foreach (var r in minute) r.ReadInBulk = bulk;
        }
    }

    public static HashSet<string> UserFolders()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        return new(new[]
        {
            home, Path.Combine(home, "Downloads"), Path.Combine(home, "OneDrive"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory), Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic)
        }.Where(p => p.Length > 0), StringComparer.OrdinalIgnoreCase);
    }

    public static List<FileRow> Scan(string root, IEnumerable<string> installFolders, Action<int>? files, CancellationToken cancel)
    {
        var rows = new List<FileRow>();
        var user = UserFolders();
        var skip = new HashSet<string>(installFolders.Select(p => p.TrimEnd('\\')).Where(p => p.Length > 3 && !user.Contains(p)), StringComparer.OrdinalIgnoreCase);
        var pending = new Stack<string>();
        pending.Push(root);
        var seen = 0;
        var found = new List<FileInfo>();
        var inside = new List<string>();
        while (pending.TryPop(out var dir) && !cancel.IsCancellationRequested)
        {
            found.Clear();
            inside.Clear();
            bool exe = false, dll = false, program = false;
            try
            {
                foreach (var entry in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Options))
                {
                    if (ProjectMarkers.Contains(entry.Name)) program = true;
                    if (entry is FileInfo f)
                    {
                        found.Add(f);
                        exe |= f.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase);
                        dll |= f.Extension.Equals(".dll", StringComparison.OrdinalIgnoreCase);
                        program |= ProjectExtensions.Contains(f.Extension) || f.Name.StartsWith("unins0", StringComparison.OrdinalIgnoreCase);
                    }
                    else if (!SkipNames.Contains(entry.Name) && !entry.Name.StartsWith('.') && !entry.Name.StartsWith("UE_") && !skip.Contains(entry.FullName))
                        inside.Add(entry.FullName);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            seen += found.Count;
            files?.Invoke(found.Count);
            if ((program || (exe && dll)) && dir != root && !user.Contains(dir)) continue;
            foreach (var d in inside) pending.Push(d);
            foreach (var f in found)
                if (Describe(f) is { } row) rows.Add(row);
        }
        return rows;
    }

    static FileRow? Describe(FileInfo f) =>
        OnlyOnline(f.Attributes) || f.Length < MinSize || !(Kinds.TryGetValue(f.Extension, out var kind) || f.Length >= 50L << 20) ? null
            : new(f.FullName, f.Length, f.CreationTimeUtc, f.LastWriteTimeUtc, f.LastAccessTimeUtc, Kinds.GetValueOrDefault(f.Extension, FileKind.Other));

    public static bool OnlyOnline(FileAttributes a) => (a & Online) != 0;
    public static FileKind KindOf(string extension) => Kinds.GetValueOrDefault(extension, FileKind.Other);
    public static bool IsProject(FileSystemInfo e) => ProjectMarkers.Contains(e.Name) || ProjectExtensions.Contains(e.Extension);

    public static List<List<FileRow>> FindCopies(IEnumerable<FileRow> rows, Action<long, long>? progress, CancellationToken cancel)
    {
        var options = new ParallelOptions { MaxDegreeOfParallelism = Math.Min(4, Environment.ProcessorCount), CancellationToken = cancel };
        var start = rows.Where(r => !r.IsFolder && r.Size >= MinSize).GroupBy(r => r.Size).Where(g => g.Skip(1).Any()).SelectMany(g => g).ToList();
        var likely = Same(start, 64 * 1024, null);
        long total = Math.Max(1, likely.Sum(r => r.Size)), done = 0;
        var groups = Group(likely, long.MaxValue, n => progress?.Invoke(Interlocked.Add(ref done, n), total));
        foreach (var g in groups)
        {
            g.Sort((a, b) => (CopyName().IsMatch(a.Name), a.Created, a.Path.Length).CompareTo((CopyName().IsMatch(b.Name), b.Created, b.Path.Length)));
            foreach (var r in g) r.Copies = g;
        }
        return groups;

        List<FileRow> Same(List<FileRow> input, long limit, Action<int>? read) => [.. Group(input, limit, read).SelectMany(g => g)];

        List<List<FileRow>> Group(List<FileRow> input, long limit, Action<int>? read)
        {
            var hashes = new string?[input.Count];
            Parallel.For(0, input.Count, options, i => hashes[i] = Hash(input[i].Path, limit, read, cancel));
            return [.. input.Select((r, i) => (Row: r, Hash: hashes[i])).Where(p => p.Hash is not null)
                .GroupBy(p => (p.Row.Size, p.Hash)).Where(g => g.Skip(1).Any()).Select(g => g.Select(p => p.Row).ToList())];
        }
    }

    [GeneratedRegex(@"\(\d+\)\.\w+$| - (kopya|copy)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CopyName();

    static string? Hash(string path, long limit, Action<int>? read, CancellationToken cancel)
    {
        var used = AccessTime(path);
        try
        {
            using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            using (var file = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 0, FileOptions.SequentialScan))
            {
                var buffer = new byte[Math.Min(limit, 1 << 20)];
                for (int n; limit > 0 && (n = file.Read(buffer, 0, (int)Math.Min(limit, buffer.Length))) > 0; limit -= n)
                {
                    cancel.ThrowIfCancellationRequested();
                    sha.AppendData(buffer, 0, n);
                    read?.Invoke(n);
                }
            }
            return Convert.ToHexString(sha.GetHashAndReset());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
        finally { if (used is { } time) RestoreAccessTime(path, time); }
    }

    public static DateTime? AccessTime(string path)
    {
        try { return File.GetLastAccessTimeUtc(path); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static void RestoreAccessTime(string path, DateTime time)
    {
        try { File.SetLastAccessTimeUtc(path, time); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    public static bool Unchanged(FileRow r)
    {
        if (r.OnDisk) return BigFolders.Unchanged(r);
        if (r.IsFolder) return Directory.Exists(r.Path) && Downloads.Measure(r.Path) == (r.Size, r.Files, r.Written);
        var f = new FileInfo(r.Path);
        return f.Exists && f.Length == r.Size && f.LastWriteTimeUtc == r.Written;
    }
}
