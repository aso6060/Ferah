// asobaba
using System.Windows;

namespace Ferah;

public partial class App : Application
{
    Mutex? _single;

    public static void Trim() => Task.Run(() => GC.Collect(GC.MaxGeneration, GCCollectionMode.Aggressive, blocking: true, compacting: true));

    public static Task<T> RunQuietly<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        new Thread(() => { try { done.SetResult(work()); } catch (Exception e) { done.SetException(e); } }) { IsBackground = true, Priority = ThreadPriority.BelowNormal }.Start();
        return done.Task;
    }

    const string OldName = "PCTemizleyici";

    static void Migrate()
    {
        try
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            var from = System.IO.Path.Combine(local, OldName);
            var to = System.IO.Path.Combine(local, "Ferah");
            if (System.IO.Directory.Exists(from))
            {
                if (!System.IO.Directory.Exists(to)) System.IO.Directory.Move(from, to);
                else
                {
                    foreach (var entry in new System.IO.DirectoryInfo(from).EnumerateFileSystemInfos())
                    {
                        var target = System.IO.Path.Combine(to, entry.Name);
                        if (System.IO.File.Exists(target) || System.IO.Directory.Exists(target))
                        {
                            if (entry.Name == "olcum.json") entry.Delete();
                        }
                        else if (entry is System.IO.DirectoryInfo d) d.MoveTo(target);
                        else ((System.IO.FileInfo)entry).MoveTo(target);
                    }
                    if (!System.IO.Directory.EnumerateFileSystemEntries(from).Any()) System.IO.Directory.Delete(from);
                }
            }
            using var old = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(@"Software\" + OldName);
            if (old is null) return;
            using var now = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Ferah");
            foreach (var name in old.GetValueNames())
                if (now.GetValue(name) is null) now.SetValue(name, old.GetValue(name)!, old.GetValueKind(name));
        }
        catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
    }

        protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        if ((WinUpdate.TryRunElevated(e.Args) ?? DeepClean.TryRunElevated(e.Args) ?? Maintenance.TryRunElevated(e.Args) ?? GhostEntry.TryRunElevated(e.Args)) is { } code)
        {
            Environment.Exit(code);
            return;
        }
        _single = new Mutex(true, "Ferah.Tek", out var first);
        if (!first)
        {
            MessageBox.Show("Ferah zaten açık.", "Ferah");
            Shutdown();
            return;
        }
        Migrate();
        System.Windows.Media.RenderOptions.ProcessRenderMode = System.Windows.Interop.RenderMode.SoftwareOnly;
        new MainWindow().Show();
    }
}
