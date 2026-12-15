using System.IO;
using System.Text.RegularExpressions;

namespace Ferah;

public static partial class Leftovers
{
    static readonly HashSet<string> Shared = new(StringComparer.OrdinalIgnoreCase)
    {
        "microsoft", "windows", "google", "adobe", "mozilla", "nvidia", "nvidiacorporation", "intel", "amd", "commonfiles", "packages", "programs", "temp",
        "java", "oracle", "python", "steam", "apple", "applecomputer", "games", "update", "updater", "cache", "data", "system", "driver", "drivers", "setup", "launcher", "desktop", "electron"
    };

    public static List<string> Find(ProgramEntry removed, IEnumerable<ProgramEntry> installed)
    {
        static string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
        var local = Folder(Environment.SpecialFolder.LocalApplicationData);
        return Find(removed, installed,
        [
            local, Path.Combine(local, "Programs"), Path.Combine(Path.GetDirectoryName(local)!, "LocalLow"), Folder(Environment.SpecialFolder.ApplicationData),
            Folder(Environment.SpecialFolder.CommonApplicationData), Folder(Environment.SpecialFolder.ProgramFiles), Folder(Environment.SpecialFolder.ProgramFilesX86)
        ]);
    }

    public static List<string> Find(ProgramEntry removed, IEnumerable<ProgramEntry> installed, string[] roots)
    {
        var name = Normalize(removed.Name);
        var maker = Normalize(removed.Publisher);
        var others = installed.Where(p => p != removed).ToList();
        var found = new List<string>();
        if (name.Length < 4 || Shared.Contains(name) || others.Any(p => Normalize(p.Name) is var n && (n.StartsWith(name) || name.StartsWith(n) && n.Length >= 4))) return found;
        foreach (var root in roots.Where(Directory.Exists))
            foreach (var dir in Children(root))
            {
                var folder = Normalize(Path.GetFileName(dir));
                if (folder == name) Add(dir);
                else if (maker.Length >= 4 && folder == maker)
                    foreach (var inner in Children(dir).Where(d => Normalize(Path.GetFileName(d)) == name)) Add(inner);
            }
        return found;

        void Add(string dir)
        {
            if (!others.Any(p => p.Folder is { Length: > 3 } f && (f.TrimEnd('\\') + "\\").StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase))) found.Add(dir);
        }
    }

    static IEnumerable<string> Children(string root)
    {
        try { return Directory.GetDirectories(root, "*", new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System }); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    static string Normalize(string name) => Symbols().Replace(Version().Replace(name, ""), "").ToLowerInvariant();

    [GeneratedRegex(@"\((x64|x86|64-bit|32-bit|user)[^)]*\)|\b(version|sürümü)\b|\bv?\d+(\.\d+)+\b", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Version();

    [GeneratedRegex(@"[^\p{L}\p{N}]")]
    private static partial Regex Symbols();

    public static long Size(IEnumerable<string> folders) => folders.Sum(f =>
        new DirectoryInfo(f).EnumerateFiles("*", new EnumerationOptions { RecurseSubdirectories = true, IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint }).Sum(i => i.Length));
}
