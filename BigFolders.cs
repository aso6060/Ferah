using System.IO;
using System.Runtime.InteropServices;

namespace Ferah;

public static class BigFolders
{
    const long Min = 1L << 30;
    const int Depth = 4;

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] static extern uint GetCompressedFileSizeW(string path, out uint high);

    static readonly EnumerationOptions Top = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    static readonly HashSet<string> CacheNames = new(StringComparer.OrdinalIgnoreCase)
    {
        "DXCache", "GLCache", "D3DSCache", "DxCache", "Cache", "Caches", "cache", "Code Cache", "GPUCache", "ShaderCache", "Shaders", "crx_cache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache", "GrShaderCache", "Service Worker", "INetCache", "CrashDumps", "logs", "htmlcache", "DerivedDataCache", "npm-cache", "pip"
    };

    static readonly HashSet<string> Shared = new(StringComparer.OrdinalIgnoreCase) { "Temp", "Packages", "Programs", "Microsoft", "Google", "Local", "LocalLow", "Roaming" };

    static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase) { "Windows", "Windows Defender", "Windows NT", "WindowsApps", "Microsoft Help", "Start Menu", "Package Cache", "Packages\\Microsoft.Windows" };

    sealed class Node(string path)
    {
        public string Path = path;
        public long Bytes;
        public int Files;
        public DateTime Newest;
        public List<Node> Inside = [];
    }

    public static List<FileRow> Find(IEnumerable<string> installFolders, Action<int>? seen, CancellationToken cancel)
    {
        var installed = installFolders.Select(p => p.TrimEnd('\\') + "\\").Where(p => p.Length > 4).ToList();
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var roots = new List<(string Path, bool Mine)>
        {
            (local, false), (Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), false), (Path.Combine(home, @"AppData\LocalLow"), false),
            (Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), false)
        };
        foreach (var f in new[] { Environment.SpecialFolder.DesktopDirectory, Environment.SpecialFolder.MyDocuments, Environment.SpecialFolder.MyPictures, Environment.SpecialFolder.MyVideos, Environment.SpecialFolder.MyMusic })
            roots.Add((Environment.GetFolderPath(f), true));

        var rows = new List<FileRow>();
        var done = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (root, mine) in roots.Where(r => r.Path.Length > 0 && Directory.Exists(r.Path)))
        {
            if (!done.Add(root)) continue;
            IEnumerable<string> dirs;
            try { dirs = [.. Directory.EnumerateDirectories(root, "*", Top)]; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { continue; }
            foreach (var dir in dirs)
            {
                cancel.ThrowIfCancellationRequested();
                if (Never.Contains(Path.GetFileName(dir)) || done.Contains(dir)) continue;
                var node = Tally(dir, 1, seen, cancel);
                if (node.Bytes >= Min) Emit(node, mine, root);
            }
        }
        return rows;

        bool IsProgram(string path) => installed.Any(p => (path + "\\").StartsWith(p, StringComparison.OrdinalIgnoreCase));
        bool HasProgram(string path) => installed.Any(p => p.StartsWith(path + "\\", StringComparison.OrdinalIgnoreCase));

        void Emit(Node node, bool mine, string root)
        {
            var name = Path.GetFileName(node.Path);
            if (Never.Contains(name) || name.StartsWith("Microsoft.Windows", StringComparison.OrdinalIgnoreCase) || name.StartsWith("MicrosoftWindows.", StringComparison.OrdinalIgnoreCase) || IsProgram(node.Path)) return;
            var main = node.Inside.Any(n => n.Bytes >= node.Bytes * 7 / 10);
            var shared = Shared.Contains(name) && Path.GetDirectoryName(node.Path)!.Equals(root, StringComparison.OrdinalIgnoreCase);
            if (!mine && (shared || main || HasProgram(node.Path)))
            {
                foreach (var n in node.Inside) Emit(n, mine, root);
                return;
            }
            rows.Add(Row(node, mine ? Verdict.Yours("Kendi klasörün. Silmeden önce klasör düğmesiyle içine bak.") : Judge(node.Path, root)));
        }
    }

    static Verdict Judge(string path, string root)
    {
        var name = Path.GetFileName(path);
        var owner = path[(root.Length + 1)..].Split('\\').FirstOrDefault(s => !Shared.Contains(s)) ?? name;
        if (name is "User Data" or "Profiles" || path.Contains(@"\User Data\", StringComparison.OrdinalIgnoreCase))
            return Verdict.Stop($"{owner} tarayıcısının profili: yer imleri, şifreler, geçmiş. Tarayıcının kendi ayarlarından temizle.");
        var parts = path[(root.Length + 1)..].Split('\\');
        if (parts is ["Temp", "claude", ..])
            return Verdict.Caution("Claude'un çalışma klasörü. Claude açıkken silme; kapalıyken silinebilir.");
        if (parts[0].Equals("Temp", StringComparison.OrdinalIgnoreCase))
            return Verdict.Safe("Geçici dosyalar. Açık bir program kullanıyorsa silinmez.");
        if (parts.Any(CacheNames.Contains))
            return Verdict.Safe($"{owner} önbelleği. Silinirse gerektiğinde yeniden oluşur; ilk açılışta biraz yavaşlayabilir.");
        return Verdict.Caution($"{owner} programının verisi: ayarlar, kayıtlar, indirilmiş içerik veya oyun dünyaları olabilir. Ne olduğunu bilmiyorsan silme.");
    }

    static FileRow Row(Node n, Verdict risk)
    {
        var made = Directory.GetCreationTimeUtc(n.Path);
        return new(n.Path, n.Bytes, made, n.Newest, n.Newest, FileKind.Other) { IsFolder = true, OnDisk = true, Files = n.Files, Risk = risk, Title = $"{Path.GetFileName(Path.GetDirectoryName(n.Path))} › {Path.GetFileName(n.Path)}" };
    }

    static Node Tally(string path, int depth, Action<int>? seen, CancellationToken cancel)
    {
        var node = new Node(path);
        var count = 0;
        try
        {
            foreach (var e in new DirectoryInfo(path).EnumerateFileSystemInfos("*", Top))
            {
                if (e is FileInfo f)
                {
                    node.Bytes += OnDisk(f);
                    node.Files++;
                    count++;
                    if (f.LastWriteTimeUtc > node.Newest) node.Newest = f.LastWriteTimeUtc;
                    continue;
                }
                cancel.ThrowIfCancellationRequested();
                var inner = Tally(e.FullName, depth + 1, seen, cancel);
                node.Bytes += inner.Bytes;
                node.Files += inner.Files;
                if (inner.Newest > node.Newest) node.Newest = inner.Newest;
                if (depth < Depth && inner.Bytes >= Min) node.Inside.Add(inner);
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        seen?.Invoke(count);
        return node;
    }

    static long OnDisk(FileInfo f)
    {
        if ((f.Attributes & (FileAttributes.SparseFile | FileAttributes.Compressed)) == 0) return f.Length;
        var low = GetCompressedFileSizeW(f.FullName, out var high);
        return low == uint.MaxValue && Marshal.GetLastWin32Error() != 0 ? f.Length : ((long)high << 32) + low;
    }

    public static bool Unchanged(FileRow r)
    {
        if (!Directory.Exists(r.Path)) return false;
        if (r.Risk?.Level == RiskLevel.Safe) return true;
        var n = Tally(r.Path, Depth, null, default);
        return n.Bytes == r.Size && n.Files == r.Files && n.Newest == r.Written;
    }
}
