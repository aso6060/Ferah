using System.IO;
using System.Text.Json;

namespace Ferah;

public sealed class SizeCache
{
    public sealed record Entry(int Files, long Bytes, DateTime Time, long Stamp = 0);

    const string Program = "|program|";

    public Dictionary<string, Entry> Sizes { get; set; } = [];
    public string[] Projects { get; set; } = [];
    public DateTime ProjectsTime { get; set; }

    static readonly string File_ = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Ferah", "olcum.json");
    static readonly Lock Gate = new();
    static SizeCache? _current;

    public static bool Fresh(DateTime time) => DateTime.UtcNow - time is { Ticks: >= 0, TotalHours: < 24 };

    public static SizeCache Load()
    {
        lock (Gate)
        {
            if (_current is not null) return _current;
            try { _current = JsonSerializer.Deserialize<SizeCache>(File.ReadAllText(File_)); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException) { }
            return _current ??= new();
        }
    }

    public (int Files, long Bytes) Measure(string path, Target t, DateTime cutoff)
    {
        var key = $"{path}|{t.Pattern}|{t.MinAgeDays}|{t.Age}";
        lock (Gate) if (Sizes.TryGetValue(key, out var known) && Fresh(known.Time)) return (known.Files, known.Bytes);
        var (files, bytes) = Engine.Measure(path, t, cutoff);
        lock (Gate) Sizes[key] = new(files, bytes, DateTime.UtcNow);
        return (files, bytes);
    }

    public Entry? LastFolder(string path)
    {
        lock (Gate) return Sizes.TryGetValue(path + Program, out var known) && Kept(path + Program, known) ? known : null;
    }

    public void SetFolder(string path, int files, long bytes, long stamp)
    {
        lock (Gate) Sizes[path + Program] = new(files, bytes, DateTime.UtcNow, stamp);
    }

    static bool Kept(string key, Entry e) => key.EndsWith(Program) ? DateTime.UtcNow - e.Time is { Ticks: >= 0, TotalDays: < 60 } : Fresh(e.Time);

    public void Clear()
    {
        lock (Gate)
        {
            foreach (var key in Sizes.Keys.Where(k => !k.EndsWith(Program)).ToList()) Sizes.Remove(key);
            ProjectsTime = default;
        }
    }

    public static void Forget(string path)
    {
        lock (Gate)
            foreach (var key in _current?.Sizes.Keys.Where(k => k.StartsWith(path + "|", StringComparison.OrdinalIgnoreCase)).ToList() ?? []) _current!.Sizes.Remove(key);
    }

    public void Save()
    {
        try
        {
            string json;
            lock (Gate)
            {
                foreach (var old in Sizes.Where(p => !Kept(p.Key, p.Value)).Select(p => p.Key).ToList()) Sizes.Remove(old);
                json = JsonSerializer.Serialize(this);
            }
            Directory.CreateDirectory(Path.GetDirectoryName(File_)!);
            File.WriteAllText(File_, json);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}
