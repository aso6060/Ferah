using System.Diagnostics;

namespace Ferah;

public sealed record PendingUpdate(string Id, string Title, long Bytes, bool Installable);

public enum InstallResult { Ok = 0, Partial = 1, Failed = 2, Restart = 10 }

public static class WinUpdate
{
    const string Flag = "--windows-update-kur";
    const string Query = "IsInstalled=0 and IsHidden=0";

    static dynamic Create(string progId) => Activator.CreateInstance(Type.GetTypeFromProgID(progId, true)!)!;

    public static List<PendingUpdate> Search()
    {
        var list = new List<PendingUpdate>();
        var updates = Create("Microsoft.Update.Session").CreateUpdateSearcher().Search(Query).Updates;
        for (var i = 0; i < (int)updates.Count; i++)
        {
            var u = updates.Item(i);
            list.Add(new((string)u.Identity.UpdateID, (string)u.Title, (long)(decimal)u.MaxDownloadSize,
                (bool)u.EulaAccepted && !(bool)u.InstallationBehavior.CanRequestUserInput));
        }
        return list;
    }

    public static async Task<InstallResult> InstallAsync(IEnumerable<string> ids)
    {
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        info.ArgumentList.Add(Flag);
        foreach (var id in ids) info.ArgumentList.Add(id);
        using var p = Process.Start(info)!;
        await p.WaitForExitAsync();
        return Enum.IsDefined((InstallResult)p.ExitCode) ? (InstallResult)p.ExitCode : InstallResult.Failed;
    }

    public static int? TryRunElevated(string[] args)
    {
        if (args.Length == 0 || args[0] != Flag) return null;
        try
        {
            var ids = args.Skip(1).Where(a => Guid.TryParse(a, out _)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var session = Create("Microsoft.Update.Session");
            var found = session.CreateUpdateSearcher().Search(Query).Updates;
            var chosen = Create("Microsoft.Update.UpdateColl");
            for (var i = 0; i < (int)found.Count; i++)
                if (ids.Contains((string)found.Item(i).Identity.UpdateID) && (bool)found.Item(i).EulaAccepted) chosen.Add(found.Item(i));
            if ((int)chosen.Count == 0) return (int)InstallResult.Failed;

            var downloader = session.CreateUpdateDownloader();
            downloader.Updates = chosen;
            downloader.Download();
            var installer = session.CreateUpdateInstaller();
            installer.Updates = chosen;
            var result = installer.Install();
            if ((int)result.ResultCode is not (2 or 3)) return (int)InstallResult.Failed;
            if ((int)result.ResultCode == 3 || (int)chosen.Count < ids.Count) return (int)InstallResult.Partial;
            return (int)((bool)result.RebootRequired ? InstallResult.Restart : InstallResult.Ok);
        }
        catch (Exception) { return (int)InstallResult.Failed; }
    }
}
