using System.Diagnostics;
using System.Text;
using System.Text.RegularExpressions;

namespace Ferah;

public sealed record ProgramUpdate(string Name, string Id, string Installed, string Available);

public static partial class Winget
{
    public static async Task<List<ProgramUpdate>> SearchAsync()
    {
        var (_, output) = await RunAsync("upgrade", "--source", "winget", "--accept-source-agreements", "--disable-interactivity");
        return Parse(output);
    }

    public static async Task<bool> UpgradeAsync(string id) =>
        PackageId().IsMatch(id) && (await RunAsync("upgrade", "--id", id, "--exact", "--source", "winget", "--silent",
            "--accept-package-agreements", "--accept-source-agreements", "--disable-interactivity")).Code == 0;

    [GeneratedRegex(@"^[\w][\w.+-]+$")]
    private static partial Regex PackageId();

    public static List<ProgramUpdate> Parse(string output)
    {
        var list = new List<ProgramUpdate>();
        var lines = output.Split('\n').Select(l => l[(l.TrimEnd('\r').LastIndexOf('\r') + 1)..].TrimEnd()).ToArray();
        var rule = Array.FindIndex(lines, l => l.Length > 20 && l.All(c => c == '-'));
        if (rule < 1) return list;
        var at = Word().Matches(lines[rule - 1]).Select(m => m.Index).ToArray();
        if (at.Length < 4) return list;
        foreach (var line in lines.Skip(rule + 1))
        {
            if (line.Length <= at[3]) break;
            string Cell(int i) => line[at[i]..(i + 1 < at.Length ? Math.Min(at[i + 1], line.Length) : line.Length)].Trim();
            var id = Cell(1);
            if (!PackageId().IsMatch(id) || !id.Contains('.')) break;
            list.Add(new(Cell(0), id, Cell(2), Cell(3)));
        }
        return list;
    }

    [GeneratedRegex(@"\S+")]
    private static partial Regex Word();

    static async Task<(int Code, string Output)> RunAsync(params string[] args)
    {
        var info = new ProcessStartInfo("winget") { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true, StandardOutputEncoding = Encoding.UTF8 };
        foreach (var a in args) info.ArgumentList.Add(a);
        using var p = Process.Start(info)!;
        var output = await p.StandardOutput.ReadToEndAsync();
        await p.WaitForExitAsync();
        return (p.ExitCode, output);
    }
}
