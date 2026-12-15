using System.IO;
using System.Text.RegularExpressions;

namespace Ferah;

public static partial class ProjectJunk
{
    const int MaxDepth = 7;
    const string Rebuild = "Yeniden oluşur, proje bir kez yavaş açılır";
    const string Records = "Eski kayıtlar";

    static readonly EnumerationOptions Options = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System };

    static readonly HashSet<string> Skip = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Windows.old", "Program Files", "Program Files (x86)", "ProgramData", "AppData", "Recovery", "PerfLogs", "WindowsApps", "WpSystem", "XboxGames",
        "node_modules", ".git", "steamapps", "Riot Games", "Epic Games", "$Recycle.Bin", "System Volume Information"
    };

    public static Target[] Find(IEnumerable<string> drives, SizeCache? cache = null)
    {
        if (cache is null || !SizeCache.Fresh(cache.ProjectsTime))
        {
            var found = new List<string>();
            foreach (var drive in drives) Walk(drive, 0, found);
            if (cache is null) return Expand(drives, found);
            cache.Projects = [.. found];
            cache.ProjectsTime = DateTime.UtcNow;
        }
        return Expand(drives, cache.Projects);
    }

    static Target[] Expand(IEnumerable<string> drives, IEnumerable<string> projects)
    {
        var list = new List<Target>();
        foreach (var drive in drives) Roots(drive, list);
        foreach (var dir in projects) Recognize(dir, list);
        return [.. list];
    }

    static void Roots(string drive, List<Target> list)
    {
        foreach (var dir in Directories(drive).Where(d => Extracted().IsMatch(Path.GetFileName(d))))
            list.Add(new(dir, "Yarım kalmış Windows kurulumu", MinAgeDays: 30, Note: "Kurulumdan artan geçici klasör", Group: Category.Windows));
    }

    [GeneratedRegex("^[0-9a-f]{18,32}$")]
    private static partial Regex Extracted();

    static string[] Directories(string path)
    {
        try { return Directory.GetDirectories(path, "*", Options); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    static void Walk(string dir, int depth, List<string> found)
    {
        var children = Directories(dir);
        var targets = new List<Target>();
        var stop = Recognize(dir, targets, children);
        if (targets.Count > 0) found.Add(dir);
        if (stop || depth >= MaxDepth) return;
        foreach (var child in children)
            if (!Skip.Contains(Path.GetFileName(child))) Walk(child, depth + 1, found);
    }

    static bool Recognize(string dir, List<Target> list, string[]? children = null)
    {
        var names = (children ?? Directories(dir)).Select(c => Path.GetFileName(c)!).ToHashSet(StringComparer.OrdinalIgnoreCase);

        if (names.Contains("steamapps")) Steam(Path.Combine(dir, "steamapps"), list);
        if (names.Contains("Engine") && (Directory.Exists(Path.Combine(dir, "Engine", "Binaries")) || Directory.Exists(Path.Combine(dir, "Engine", "Build")))) return true;
        if (names.Contains("Assets") && names.Contains("ProjectSettings")) { Unity(dir, list); return true; }
        if (names.Contains("Intermediate") || names.Contains("Saved") || names.Contains(".vs"))
        {
            bool unreal;
            try { unreal = Directory.EnumerateFiles(dir, "*.uproject", Options).Any(); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
            if (unreal) { Unreal(dir, list); return true; }
        }
        return false;
    }

    static void Unreal(string dir, List<Target> list)
    {
        const string editor = "UnrealEditor", app = "Unreal Engine";
        var name = $"Unreal · {Path.GetFileName(dir)}";
        list.Add(new(Path.Combine(dir, "Intermediate"), $"{name} · ara dosyalar", editor, app, Note: Rebuild, Keep: "ProjectFiles"));
        list.Add(new(Path.Combine(dir, "DerivedDataCache"), $"{name} · önbellek", editor, app, Note: Rebuild));
        var saved = Path.Combine(dir, "Saved");
        foreach (var cache in Directories(saved).Where(d => Path.GetFileName(d).StartsWith("webcache", StringComparison.OrdinalIgnoreCase)))
            list.Add(new(cache, $"{name} · tarayıcı önbelleği", editor, app));
        list.Add(new(Path.Combine(saved, "Logs"), $"{name} · kayıtlar", editor, app, 7, Note: Records));
        list.Add(new(Path.Combine(saved, "Crashes"), $"{name} · çökme kayıtları", editor, app, 7, Note: Records));
        list.Add(new(Path.Combine(dir, ".vs"), $"{name} · Visual Studio dizini", "devenv", "Visual Studio", Pattern: "*.vsidx;*.ipch;*.db;*.db-shm;*.db-wal", Note: "Yeniden oluşur"));
    }

    static void Unity(string dir, List<Target> list)
    {
        const string editor = "Unity", app = "Unity";
        var name = $"Unity · {Path.GetFileName(dir)}";
        list.Add(new(Path.Combine(dir, "Library"), $"{name} · Library", editor, app, Note: Rebuild));
        list.Add(new(Path.Combine(dir, "Logs"), $"{name} · kayıtlar", editor, app, 7, Note: Records));
    }

    static void Steam(string apps, List<Target> list)
    {
        list.Add(new(Path.Combine(apps, "shadercache"), "Steam · oyun önbelleği (shader)", "steam", "Steam", 1, Group: Category.Game));
        list.Add(new(Path.Combine(apps, "temp"), "Steam · geçici dosyalar", "steam", "Steam", 7, Group: Category.Windows));
    }
}
