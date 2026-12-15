using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32;

namespace Ferah;

public static class PowerPlan
{
    const string Ultimate = "e9a42b02-d5df-448d-aa00-03f14749eb61";
    const string Balanced = "381b4222-f694-41f0-9685-ff5bb260df2e";
    const string Settings = @"Software\Ferah";
    public static readonly Guid Own = new("7c1d0f5e-3b52-4b0e-9a65-5043544d5a01");

    public static Guid Active()
    {
        if (PowerGetActiveScheme(IntPtr.Zero, out var p) != 0) return Guid.Empty;
        try { return Marshal.PtrToStructure<Guid>(p); } finally { LocalFree(p); }
    }

    public static bool IsOn() => IsUltimate(Active());

    const string Schemes = @"SYSTEM\CurrentControlSet\Control\Power\User\PowerSchemes";

    static bool IsUltimate(Guid plan)
    {
        if (plan == Own || plan == new Guid(Ultimate)) return true;
        using var key = Registry.LocalMachine.OpenSubKey($@"{Schemes}\{plan}");
        return key?.GetValue("FriendlyName", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string name && name.Contains("powrprof.dll,-19,", StringComparison.OrdinalIgnoreCase);
    }

    public static Guid? Existing()
    {
        using var all = Registry.LocalMachine.OpenSubKey(Schemes);
        foreach (var name in all?.GetSubKeyNames() ?? [])
            if (Guid.TryParse(name, out var id) && id != Own && id != new Guid(Ultimate) && IsUltimate(id)) return id;
        return null;
    }

    public static bool Set(bool on)
    {
        if (on == IsOn()) return true;
        if (on)
        {
            var before = Active();
            var plan = Existing();
            if (plan is null && !Create()) return false;
            using (var key = Registry.CurrentUser.CreateSubKey(Settings)) key.SetValue("OncekiGucPlani", before.ToString());
            Run("/setactive", (plan ?? Own).ToString());
            if (IsOn()) return true;
            Remove();
            return false;
        }
        using (var key = Registry.CurrentUser.OpenSubKey(Settings))
            if (!Guid.TryParse(key?.GetValue("OncekiGucPlani") as string, out var previous) || IsUltimate(previous) || Run("/setactive", previous.ToString()) != 0)
                Run("/setactive", Balanced);
        if (IsOn()) return false;
        Remove();
        return true;
    }

    public static bool Create()
    {
        Remove();
        return Run("/duplicatescheme", Ultimate, Own.ToString()) == 0;
    }

    public static bool Remove() => Active() != Own && Run("/delete", Own.ToString()) == 0;

    static int Run(params string[] args)
    {
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "powercfg.exe"), args) { UseShellExecute = false, CreateNoWindow = true })!;
        p.WaitForExit();
        return p.ExitCode;
    }

    [DllImport("powrprof.dll")] static extern uint PowerGetActiveScheme(IntPtr root, out IntPtr scheme);
    [DllImport("kernel32.dll")] static extern IntPtr LocalFree(IntPtr memory);
}
