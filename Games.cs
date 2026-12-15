using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Ferah;

public static partial class Games
{
    const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
    static readonly EnumerationOptions Top = new() { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };

    sealed record Found(string Name, string Maker, string Folder, string Store, string Command = "", string? Exe = null);

    static string Env(Environment.SpecialFolder f) => Environment.GetFolderPath(f);
    static string Local => Env(Environment.SpecialFolder.LocalApplicationData);
    static string Roaming => Env(Environment.SpecialFolder.ApplicationData);

    public static List<ProgramEntry> Find(IReadOnlyList<ProgramEntry> listed, IReadOnlyCollection<string> known)
    {
        var games = new List<ProgramEntry>();
        var places = known.Select(Clean).OfType<string>().ToHashSet(StringComparer.OrdinalIgnoreCase);
        var steamIds = listed.Select(p => SteamUrl().Match(p.UninstallCommand)).Where(m => m.Success).Select(m => m.Groups[1].Value).ToHashSet();
        foreach (var source in new Func<IEnumerable<Found>>[] { Epic, () => Steam(steamIds), Gog, Ubisoft, Ea, Heroic, Itch })
        {
            List<Found> found;
            try { found = [.. source()]; }
            catch (Exception e) when (IsExpected(e)) { continue; }
            foreach (var g in found)
                if (Clean(g.Folder) is { } folder && Directory.Exists(folder) && places.Add(folder))
                    games.Add(Entry(g with { Folder = folder }));
        }
        foreach (var folder in Loose(places))
            games.Add(new(NameOf(folder), "", 0, "", default, default, "", Exe(folder), Folder: folder, Store: LooseStore));
        return games;
    }

    public const string LooseStore = "Klasör";

    static ProgramEntry Entry(Found g) => new(g.Name.Trim(), g.Maker.Trim(), 0, g.Command, default, default, "", g.Exe ?? Exe(g.Folder), Folder: g.Folder, Store: g.Store);

    static bool IsExpected(Exception e) => e is IOException or UnauthorizedAccessException or JsonException or InvalidOperationException or KeyNotFoundException or FormatException or ArgumentException or NotSupportedException or System.Security.SecurityException;

    static string? Clean(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        try { return Path.GetFullPath(path.Trim('"', ' ').Replace('/', '\\')).TrimEnd('\\') is { Length: > 3 } full ? full : null; }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or IOException) { return null; }
    }

    static string ReadText(string path)
    {
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return reader.ReadToEnd();
    }

    static string Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString()! : "";

    static IEnumerable<Found> Epic()
    {
        var result = new Dictionary<string, Found>(StringComparer.OrdinalIgnoreCase);
        var data = new List<string> { Path.Combine(Local, "com.epicgames.eglv2"), Path.Combine(Env(Environment.SpecialFolder.CommonApplicationData), @"Epic\EpicGamesLauncher\Data") };
        foreach (var (hive, view) in new[] { (RegistryHive.CurrentUser, RegistryView.Registry64), (RegistryHive.LocalMachine, RegistryView.Registry32), (RegistryHive.LocalMachine, RegistryView.Registry64) })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            using var key = root.OpenSubKey(@"Software\Epic Games\EpicGamesLauncher");
            if (key?.GetValue("AppDataPath") is string path && Clean(path) is { } clean) data.Add(clean);
        }
        foreach (var folder in data.Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists))
        {
            try { foreach (var g in EpicNew(folder)) result.TryAdd(g.Folder, g); } catch (Exception e) when (IsExpected(e)) { }
            try { foreach (var g in EpicOld(Path.Combine(folder, "Manifests"))) result.TryAdd(g.Folder, g); } catch (Exception e) when (IsExpected(e)) { }
        }
        return result.Values;
    }

    static IEnumerable<Found> EpicOld(string folder)
    {
        if (!Directory.Exists(folder)) yield break;
        foreach (var file in Directory.EnumerateFiles(folder, "*.item"))
        {
            Found? game = null;
            try
            {
                using var json = JsonDocument.Parse(ReadText(file));
                var e = json.RootElement;
                var parts = e.TryGetProperty("AppCategories", out var c) && c.ValueKind == JsonValueKind.Array ? c.EnumerateArray().Select(x => x.GetString() ?? "").ToArray() : [];
                if (parts.Length > 0 && !parts.Any(IsEpicApp)) continue;
                if (Clean(Str(e, "InstallLocation")) is { } at) game = new(Str(e, "DisplayName") is { Length: > 0 } name ? name : NameOf(at), "", at, "Epic Games", "", ExeAt(at, Str(e, "LaunchExecutable")));
            }
            catch (Exception x) when (IsExpected(x)) { }
            if (game is not null) yield return game;
        }
    }

    static IEnumerable<Found> EpicNew(string folder)
    {
        var file = Path.Combine(folder, "installations.jsonl");
        if (!File.Exists(file)) yield break;
        var titles = new Dictionary<string, (string Title, string Maker, bool App)>();
        try
        {
            foreach (var catalog in Directory.EnumerateFiles(Path.Combine(folder, "cache"), "catalog-cache.json", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, MaxRecursionDepth = 2 }))
            {
                using var json = JsonDocument.Parse(ReadText(catalog));
                if (!json.RootElement.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Object) continue;
                foreach (var pair in items.EnumerateObject())
                {
                    var item = pair.Value.ValueKind == JsonValueKind.Object && pair.Value.TryGetProperty("item", out var inner) ? inner : pair.Value;
                    var app = item.ValueKind == JsonValueKind.Object && item.TryGetProperty("categories", out var c) && c.ValueKind == JsonValueKind.Array && c.EnumerateArray().Any(x => IsEpicApp(Str(x, "path")));
                    titles[pair.Name] = (Str(item, "title"), Str(item, "developer"), app);
                }
            }
        }
        catch (Exception e) when (IsExpected(e)) { }
        var last = new Dictionary<string, Found?>(StringComparer.OrdinalIgnoreCase);
        foreach (var line in ReadText(file).Split('\n'))
        {
            if (line.Trim().Length == 0) continue;
            try
            {
                using var json = JsonDocument.Parse(line);
                var e = json.RootElement;
                if (Clean(Str(e, "dir")) is not { } at) continue;
                var run = Str(e, "launchExecutable");
                var known = titles.TryGetValue(Str(e, "itemId"), out var t);
                if (known ? !t.App : run.Length == 0) continue;
                last[at] = new(known && t.Title.Trim().Length > 0 ? t.Title : NameOf(at), t.Maker ?? "", at, "Epic Games", "", ExeAt(at, run));
            }
            catch (Exception x) when (IsExpected(x)) { }
        }
        foreach (var g in last.Values) if (g is not null) yield return g;
    }

    static bool IsEpicApp(string category) => category is "games" or "applications" or "software" or "engines" || category.StartsWith("engines/");

    static IEnumerable<Found> Steam(HashSet<string> listed)
    {
        var exe = SteamExe();
        foreach (var library in ProgramSize.SteamLibraries())
        {
            var apps = Path.Combine(library, "steamapps");
            if (!Directory.Exists(apps)) continue;
            foreach (var file in Directory.EnumerateFiles(apps, "appmanifest_*.acf", Top))
            {
                var pairs = VdfPair().Matches(ReadText(file));
                string Get(string key) => pairs.FirstOrDefault(m => m.Groups[1].Value.Equals(key, StringComparison.OrdinalIgnoreCase))?.Groups[2].Value ?? "";
                var (id, name, dir) = (Get("appid"), Get("name"), Get("installdir"));
                if (!id.All(char.IsAsciiDigit) || id.Length == 0 || id == "228980" || dir.Length == 0 || listed.Contains(id)) continue;
                yield return new(name.Length > 0 ? name : dir, "", Path.Combine(apps, "common", dir), "Steam", exe is null ? "" : $"\"{exe}\" steam://uninstall/{id}");
            }
        }
    }

    static string? SteamExe()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Valve\Steam");
        return key?.GetValue("SteamExe") is string path && Clean(path) is { } exe && File.Exists(exe) ? exe : null;
    }

    static IEnumerable<(string Id, RegistryKey Key)> Keys(string path)
    {
        foreach (var view in new[] { RegistryView.Registry32, RegistryView.Registry64 })
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
            using var all = root.OpenSubKey(path);
            foreach (var id in all?.GetSubKeyNames() ?? [])
                if (all!.OpenSubKey(id) is { } key) using (key) yield return (id, key);
        }
    }

    static IEnumerable<Found> Gog()
    {
        foreach (var (_, k) in Keys(@"SOFTWARE\GOG.com\Games"))
            if (k.GetValue("path") is string path && Clean(path) is { } at && string.IsNullOrEmpty(k.GetValue("dependsOn") as string))
                yield return new(k.GetValue("gameName") as string ?? NameOf(at), "", at, "GOG",
                    k.GetValue("uninstallCommand") is string command && Clean(command) is { } file && File.Exists(file) ? $"\"{file}\"" : "", ExeAt(at, k.GetValue("exe") as string ?? ""));
    }

    static IEnumerable<Found> Ubisoft()
    {
        foreach (var (id, k) in Keys(@"SOFTWARE\Ubisoft\Launcher\Installs"))
            if (k.GetValue("InstallDir") is string path && Clean(path) is { } at && id.All(char.IsAsciiDigit))
                yield return new(NameOf(at), "Ubisoft", at, "Ubisoft Connect", Protocol("uplay") is { } exe ? $"\"{exe}\" uplay://uninstall/{id}" : "");
    }

    static IEnumerable<Found> Ea()
    {
        foreach (var path in new[] { @"SOFTWARE\EA Games", @"SOFTWARE\Electronic Arts\EA Games", @"SOFTWARE\EA Sports", @"SOFTWARE\Origin Games" })
            foreach (var (id, k) in Keys(path))
                if ((k.GetValue("Install Dir") ?? k.GetValue("InstallDir")) is string dir && Clean(dir) is { } at)
                    yield return new((k.GetValue("DisplayName") as string) is { Length: > 0 } name ? name : id.All(char.IsAsciiDigit) ? NameOf(at) : id, "Electronic Arts", at, "EA app");
    }

    static IEnumerable<Found> Heroic()
    {
        var home = Env(Environment.SpecialFolder.UserProfile);
        foreach (var file in new[] { Path.Combine(Roaming, @"heroic\legendaryConfig\legendary\installed.json"), Path.Combine(home, @".config\legendary\installed.json"), Path.Combine(Roaming, @"heroic\gog_store\installed.json"), Path.Combine(Roaming, @"heroic\nile_config\nile\installed.json") }.Where(File.Exists))
        {
            var list = new List<Found>();
            try
            {
                using var json = JsonDocument.Parse(ReadText(file));
                var root = json.RootElement;
                var items = root.ValueKind == JsonValueKind.Array ? root.EnumerateArray().ToList()
                    : root.TryGetProperty("installed", out var inner) && inner.ValueKind == JsonValueKind.Array ? inner.EnumerateArray().ToList() : root.EnumerateObject().Select(p => p.Value).ToList();
                foreach (var e in items)
                    if (Clean(Str(e, "install_path") is { Length: > 0 } p ? p : Str(e, "path")) is { } at)
                        list.Add(new(Str(e, "title") is { Length: > 0 } title ? title : NameOf(at), "", at, "Heroic", "", ExeAt(at, Str(e, "executable"))));
            }
            catch (Exception x) when (IsExpected(x)) { }
            foreach (var g in list) yield return g;
        }
    }

    static IEnumerable<Found> Itch()
    {
        var apps = Path.Combine(Roaming, @"itch\apps");
        return Directory.Exists(apps) ? Directory.EnumerateDirectories(apps, "*", Top).Where(d => !Path.GetFileName(d).Equals("downloads", StringComparison.OrdinalIgnoreCase)).Select(d => new Found(NameOf(d), "", d, "itch.io")) : [];
    }

    static readonly HashSet<string> Never = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Windows.old", "Users", "ProgramData", "PerfLogs", "Recovery", "inetpub", "$Recycle.Bin", "System Volume Information", "WindowsApps", "ModifiableWindowsApps", "WpSystem", "MSOCache", "Config.Msi", "Intel", "AMD", "NVIDIA", "Drivers",
        "XboxGames", "Microsoft", "Common Files", "Unity", "Unity Hub", "node_modules", "AppData", "Packages", "EasyAntiCheat", "EasyAntiCheat_EOS", "BattlEye"
    };

    static IEnumerable<string> Loose(HashSet<string> places)
    {
        var roots = new List<(string Path, int Depth)>();
        foreach (var d in DiskScan.FixedDrives()) roots.Add((d, 2));
        foreach (var l in ProgramSize.SteamLibraries()) roots.Add((Path.Combine(l, @"steamapps\common"), 1));
        roots.Add((Env(Environment.SpecialFolder.DesktopDirectory), 2));
        if (Downloads.Folder() is { } downloads) roots.Add((downloads, 2));
        roots.Add((Path.Combine(Env(Environment.SpecialFolder.MyDocuments), "My Games"), 1));

        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (root, depth) in roots.Where(r => Directory.Exists(r.Path))) Look(root, depth);
        return found;

        void Look(string folder, int depth)
        {
            IEnumerable<string> inside;
            try { inside = [.. Directory.EnumerateDirectories(folder, "*", Top)]; }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return; }
            foreach (var dir in inside)
            {
                var name = Path.GetFileName(dir);
                if (Never.Contains(name) || NotGame().IsMatch(name) || name.StartsWith('.') || name.StartsWith('$') || places.Contains(dir) || found.Contains(dir) || name.Equals("SteamLibrary", StringComparison.OrdinalIgnoreCase)) continue;
                var shared = places.Any(p => p.StartsWith(dir + "\\", StringComparison.OrdinalIgnoreCase));
                if (!shared && IsProject(dir)) continue;
                if (!shared && LooksLikeGame(dir)) { found.Add(dir); continue; }
                if (depth > 1) Look(dir, depth - 1);
            }
        }
    }

    static readonly HashSet<string> Projects = new(StringComparer.OrdinalIgnoreCase) { ".git", "ProjectSettings", "package.json", "Cargo.toml", "pyproject.toml", "project.godot", "build.gradle", "CMakeLists.txt" };
    static readonly HashSet<string> ProjectFiles = new(StringComparer.OrdinalIgnoreCase) { ".sln", ".slnx", ".csproj", ".uproject", ".vcxproj" };

    static bool IsProject(string dir)
    {
        try { return new DirectoryInfo(dir).EnumerateFileSystemInfos("*", Top).Any(e => Projects.Contains(e.Name) || ProjectFiles.Contains(e.Extension)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return true; }
    }

    [GeneratedRegex(@"^(steam_api(64)?\.dll|steam_appid\.txt|UnityPlayer\.dll|GameAssembly\.dll|EOSSDK-Win\d\d-Shipping\.dll|bink\w*\.dll|uplay_r\d\w*\.dll|upc_r\d\w*\.dll|goggame-\d+\.info|Galaxy(64)?\.dll|installerdata\.xml|BEClient(_x64)?\.dll|EasyAntiCheat\w*\.(dll|exe|sys)|.+-Win(32|64)-Shipping\.exe|metin2client\.exe|mss32\.dll|speedtreert\.dll|granny2\w*\.dll|rgss\w+\.dll|.+\.rpa|global-metadata\.dat|data\.win|vphysics\.dll|gameinfo\.txt)$", O)]
    private static partial Regex GameFile();
    [GeneratedRegex(@"^(\.egstore|\.itch|renpy|EasyAntiCheat|BattlEye|MonoBleedingEdge|__Installer)$", O)] private static partial Regex GameFolder();
    [GeneratedRegex(@"crash|crs-|unins|setup|install|redist|launcher|helper|report|update|patch|config|prereq|dxweb|overlay|cefprocess|subprocess", O)] private static partial Regex SideExe();

    public static bool LooksLikeGame(string dir)
    {
        bool mark = false, exe = false;
        var seen = 0;
        try
        {
            foreach (var e in new DirectoryInfo(dir).EnumerateFileSystemInfos("*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, MaxRecursionDepth = 4, AttributesToSkip = FileAttributes.ReparsePoint }))
            {
                if (++seen > 20000) break;
                if (e is DirectoryInfo) mark |= GameFolder().IsMatch(e.Name);
                else
                {
                    mark |= GameFile().IsMatch(e.Name);
                    exe |= e.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) && !SideExe().IsMatch(e.Name);
                }
                if (mark && exe) return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return false;
    }

    public static bool IsGame(ProgramEntry p, string? place)
    {
        if (p.Gone) return false;
        if (NotGame().IsMatch(p.Name) || AppRisk.Of(p) is not null) return false;
        if (p.Store is not null) return true;
        if (SteamUrl().IsMatch(p.UninstallCommand) || p.UninstallCommand.Contains("uplay://", StringComparison.OrdinalIgnoreCase)) return true;
        if (p.UninstallCommand.Contains("--uninstall-product", StringComparison.OrdinalIgnoreCase)) return true;
        if (Maker().IsMatch(p.Publisher)) return true;
        if (place is null || !Directory.Exists(place)) return false;
        if (place.Contains(@"\XboxGames\", StringComparison.OrdinalIgnoreCase)) return true;
        return p.StorePackage is null ? LooksLikeGame(place) : File.Exists(Path.Combine(place, "MicrosoftGame.config"));
    }

    [GeneratedRegex(@"^(blitz|gameforge client|overwolf|medal|curseforge.*|cheat engine.*|.*updater.*|soundpad|wallpaper engine|lossless scaling|godot engine|obs studio|blender|discord|crosshair .*|unreal engine|unity.*|.*launcher.*|.*social club.*|.*redistributable.*|geforce.*|nvidia.*|steelseries.*|razer.*|logitech.*|.*overlay.*)$", O)] private static partial Regex NotGame();
    [GeneratedRegex(@"^(rockstar (games|north)|riot games.*|blizzard entertainment.*|mojang.*|roblox.*|gameforge.*|wargaming.*|cd projekt.*|bethesda.*|activision.*|amazon games.*)$", O)] private static partial Regex Maker();
    [GeneratedRegex(@"steam://uninstall/(\d+)", O)] private static partial Regex SteamUrl();
    [GeneratedRegex("\"(\\w+)\"\\s+\"([^\"]*)\"")] private static partial Regex VdfPair();

    static readonly HashSet<string> Plain = new(StringComparer.OrdinalIgnoreCase) { "game", "games", "client", "bin", "app", "live", "default", "tr-tr", "en-us", "en-gb", "de-de" };

    static string NameOf(string folder)
    {
        var name = Path.GetFileName(folder);
        return Plain.Contains(name) && Path.GetFileName(Path.GetDirectoryName(folder)) is { Length: > 0 } parent ? parent : name;
    }

    static string? ExeAt(string folder, string relative)
    {
        if (relative.Length == 0 || !relative.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return null;
        return Clean(Path.Combine(folder, relative)) is { } path && File.Exists(path) ? path : null;
    }

    static string? Exe(string folder)
    {
        try
        {
            return new DirectoryInfo(folder).EnumerateFiles("*.exe", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, MaxRecursionDepth = 3, AttributesToSkip = FileAttributes.ReparsePoint })
                .Take(200).OrderBy(f => SideExe().IsMatch(f.Name) ? 1 : 0).ThenByDescending(f => f.Length).FirstOrDefault()?.FullName;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    static string? Protocol(string name)
    {
        using var key = Registry.ClassesRoot.OpenSubKey($@"{name}\shell\open\command");
        return key?.GetValue(null) is string command && Programs.Parse(command) is { } parsed && File.Exists(parsed.File) ? parsed.File : null;
    }

    public static bool OpenStore(string store)
    {
        var protocol = store switch { "Epic Games" => "com.epicgames.launcher", "Steam" => "steam", "GOG" => "goggalaxy", "Ubisoft Connect" => "uplay", "EA app" => "origin2", "Heroic" => "heroic", "itch.io" => "itch", _ => null };
        if (protocol is null || Protocol(protocol) is not { } exe) return false;
        using var p = Process.Start(new ProcessStartInfo(exe) { UseShellExecute = true });
        return true;
    }

    public static IEnumerable<string> Folders()
    {
        foreach (var source in new Func<IEnumerable<Found>>[] { Epic, Gog, Ubisoft, Ea, Heroic })
        {
            List<string> found;
            try { found = [.. source().Select(g => g.Folder)]; }
            catch (Exception e) when (IsExpected(e)) { continue; }
            foreach (var f in found) yield return f;
        }
    }
}
