using System.IO;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Ferah;

public sealed record StartupEntry(string Key, string Name, string ApprovedKey, bool Enabled);

public static partial class Startup
{
    const string Approved = @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    public static List<StartupEntry> List()
    {
        var list = new List<StartupEntry>();
        using (var run = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Run"))
            foreach (var name in run?.GetValueNames() ?? [])
                if (name.Length > 0) list.Add(new(name, Pretty(name), Approved + "Run", IsEnabled(Approved + "Run", name)));

        var folder = Environment.GetFolderPath(Environment.SpecialFolder.Startup);
        if (Directory.Exists(folder))
            foreach (var file in Directory.EnumerateFiles(folder).Select(f => Path.GetFileName(f)!))
                if (!file.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
                    list.Add(new(file, Path.GetFileNameWithoutExtension(file), Approved + "StartupFolder", IsEnabled(Approved + "StartupFolder", file)));

        return [.. list.OrderBy(e => e.Name, StringComparer.CurrentCultureIgnoreCase)];
    }

    public static bool IsEnabled(string approvedKey, string name)
    {
        using var key = Registry.CurrentUser.OpenSubKey(approvedKey);
        return key?.GetValue(name) is not byte[] { Length: > 0 } data || (data[0] & 1) == 0;
    }

    public static void Set(string approvedKey, string name, bool enabled)
    {
        var data = new byte[12];
        data[0] = enabled ? (byte)2 : (byte)3;
        if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
        using var key = Registry.CurrentUser.CreateSubKey(approvedKey);
        key.SetValue(name, data, RegistryValueKind.Binary);
    }

    static string Pretty(string name)
    {
        if (name.StartsWith("GoogleChromeAutoLaunch_")) return "Google Chrome";
        if (name.StartsWith("MicrosoftEdgeAutoLaunch_")) return "Microsoft Edge";
        return Prefix().Replace(name, "");
    }

    [GeneratedRegex(@"^(electron\.app\.|com\.squirrel\.)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex Prefix();
}
