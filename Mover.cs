using System.IO;

namespace Ferah;

public static class Mover
{
    public const string Folder = "Ferah Arşiv";
    const long Reserve = 2L << 30;

    public static string? BestDrive(IEnumerable<string> paths)
    {
        var used = paths.Select(p => Path.GetPathRoot(p)!).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return DiskScan.FixedDrives().Where(d => !used.Contains(d)).OrderByDescending(Free).FirstOrDefault();
    }

    public static bool Fits(string drive, long bytes) => Free(drive) > bytes + Reserve;

    static long Free(string drive)
    {
        try { return new DriveInfo(drive).AvailableFreeSpace; } catch (IOException) { return 0; }
    }

    public static string? Move(string path, string targetRoot)
    {
        var target = Path.Combine(targetRoot, Folder, Path.GetRelativePath(Path.GetPathRoot(path)!, path));
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            var free = target;
            for (var i = 2; File.Exists(free); i++)
                free = Path.Combine(Path.GetDirectoryName(target)!, $"{Path.GetFileNameWithoutExtension(target)} ({i}){Path.GetExtension(target)}");
            File.Move(path, free, overwrite: false);
            return free;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
