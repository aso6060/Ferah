using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;

namespace Ferah;

public enum RiskLevel { Safe, Yours, Caution, Stop }

public sealed record Verdict(RiskLevel Level, string Label, string Why)
{
    public static Verdict Safe(string why) => new(RiskLevel.Safe, "Silebilirsin", why);
    public static Verdict Yours(string why) => new(RiskLevel.Yours, "Senin dosyan", why);
    public static Verdict Caution(string why) => new(RiskLevel.Caution, "Dikkat", why);
    public static Verdict Stop(string why) => new(RiskLevel.Stop, "Dokunma", why);
}

public static partial class AppRisk
{
    const RegexOptions O = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;

    public static Verdict? Of(ProgramEntry p)
    {
        if (p.StorePackage is { } package)
            return StoreSystem().IsMatch(package) ? Verdict.Stop("Windows'un parçası. Kaldırılırsa uygulama yükleme ve güncelleme çalışmaz.")
                : StoreDriver().IsMatch(package) ? Verdict.Stop("Sürücünün ayar paneli. Ses veya ekran ayarların kaybolur.")
                : StoreMaker().IsMatch(package) ? Verdict.Caution("Bilgisayar üreticisinin aracı. Fan, pil ve klavye ayarlarını yönetiyor olabilir.") : null;
        if (p.Gone) return null;
        if (p.Folder?.Contains(@"\steamapps\", StringComparison.OrdinalIgnoreCase) == true) return null;

        if (Vendor().IsMatch(p.Publisher) && VendorDriver().IsMatch(p.Name)) return Verdict.Stop("Donanım sürücüsü. Kaldırılırsa ekran, ses veya başka bir donanım düzgün çalışmaz.");
        if (Runtime().IsMatch(p.Name)) return Verdict.Stop("Ortak sistem bileşeni. Kaldırılırsa onu kullanan oyun ve programlar açılmaz.");
        if (Driver().IsMatch(p.Name)) return Verdict.Caution("Sürücü. İlgili cihazı veya programı artık kullanmıyorsan kaldır.");
        if (AntiCheat().IsMatch(p.Name)) return Verdict.Caution("Hile koruması. Kaldırılırsa ona ihtiyaç duyan oyunlar açılmaz.");
        if (Security().IsMatch(p.Name)) return Verdict.Caution("Güvenlik programı. Kaldırırsan Windows Güvenliği'nin açık olduğunu denetle.");
        if (Maker().IsMatch(p.Name)) return Verdict.Caution("Bilgisayar üreticisinin aracı. Fan, pil, ekran veya sürücü güncellemelerini yönetiyor olabilir.");
        if (Launcher().IsMatch(p.Name)) return Verdict.Caution("Oyun başlatıcısı. Kaldırılırsa içindeki oyunlar açılmaz, bazıları birlikte silinir.");
        if (Developer().IsMatch(p.Name)) return Verdict.Caution("Yazılım geliştirme aracı. Projelerin veya başka araçlar buna ihtiyaç duyabilir.");
        return null;
    }

    [GeneratedRegex(@"nvidia|advanced micro|\bamd\b|intel|realtek|synaptics|qualcomm|mediatek|broadcom|\belan\b|conexant|cirrus|killer|alps", O)] private static partial Regex Vendor();
    [GeneratedRegex(@"driver|sürücü|chipset|physx|graphics|grafik|^amd software|audio|bluetooth|wi-?fi|wireless|ethernet|management engine|serial io|rapid storage|thunderbolt|touchpad", O)] private static partial Regex VendorDriver();
    [GeneratedRegex(@"visual c\+\+.*redistributable|(\.net|desktop|asp\.net core).*(runtime|framework)|windows app runtime|webview2|vulkan run|openal|xna framework|gameinput|application compatibility|update health|^xbox service|directx|system clr types", O)] private static partial Regex Runtime();
    [GeneratedRegex(@"\bdrivers?\b(?! (booster|easy|updater|genius|hub))|sürücüsü|phaser|equalizer apo", O)] private static partial Regex Driver();
    [GeneratedRegex(@"vanguard|anti-?cheat|battleye|faceit", O)] private static partial Regex AntiCheat();
    [GeneratedRegex(@"malwarebytes|kaspersky|\beset\b|avast|\bavg\b|bitdefender|norton|mcafee|antivir", O)] private static partial Regex Security();
    [GeneratedRegex(@"^lenovo|legion|msi center|armou?ry crate|\bdell\b|^hp |acer |nitrosense|predatorsense", O)] private static partial Regex Maker();
    [GeneratedRegex(@"^steam$|epic games launcher|riot client|battle\.net|^ea app|ubisoft connect|gog galaxy|rockstar games launcher", O)] private static partial Regex Launcher();
    [GeneratedRegex(@"^unreal engine|\bsdk\b|software development kit|sql server|visual studio(?! code)|^python \d|node\.js|^git$|openjdk|^java |rustup|anaconda|tools for office|web deploy|iis .*express", O)] private static partial Regex Developer();
    [GeneratedRegex(@"^Microsoft\.(WindowsStore|DesktopAppInstaller|SecHealthUI|StorePurchaseApp|VCLibs|UI\.Xaml|WindowsAppRuntime)", O)] private static partial Regex StoreSystem();
    [GeneratedRegex(@"Realtek|NVIDIAControlPanel|IntelGraphics|AMDRadeon|Dolby|Synaptics", O)] private static partial Regex StoreDriver();
    [GeneratedRegex(@"Lenovo|MSICenter|ArmouryCrate|DellInc|HPInc", O)] private static partial Regex StoreMaker();
}

public static class FileUse
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct RmProcess
    {
        public int Id, StartedLow, StartedHigh;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 256)] public string App;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 64)] public string Service;
        public int Type, Status, Session; [MarshalAs(UnmanagedType.Bool)] public bool Restartable;
    }
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmStartSession(out uint session, int flags, StringBuilder key);
    [DllImport("rstrtmgr.dll")] static extern int RmEndSession(uint session);
    [DllImport("rstrtmgr.dll", CharSet = CharSet.Unicode)] static extern int RmRegisterResources(uint session, uint files, string[] names, uint apps, IntPtr a, uint services, IntPtr s);
    [DllImport("rstrtmgr.dll")] static extern int RmGetList(uint session, out uint needed, ref uint count, [In, Out] RmProcess[]? list, ref uint reasons);

    static string NameOf(RmProcess p)
    {
        if (!string.IsNullOrWhiteSpace(p.App)) return p.App;
        try { using var running = System.Diagnostics.Process.GetProcessById(p.Id); return running.ProcessName; }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return "Başka bir program"; }
    }

    public static string? OfFolder(string path)
    {
        try
        {
            var files = Directory.EnumerateFiles(path, "*", new EnumerationOptions { IgnoreInaccessible = true, RecurseSubdirectories = true, AttributesToSkip = FileAttributes.ReparsePoint });
            return files.Chunk(500).Select(Holder).FirstOrDefault(name => name is not null);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }

    public static Dictionary<string, string> UsedBy(string[] paths)
    {
        var used = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Ask(paths);
        return used;

        void Ask(string[] part)
        {
            if (part.Length == 0 || Holder(part) is not { } name) return;
            if (part.Length == 1) { used[part[0]] = name; return; }
            Ask(part[..(part.Length / 2)]);
            Ask(part[(part.Length / 2)..]);
        }
    }

    static string? Holder(string[] paths)
    {
        if (RmStartSession(out var session, 0, new StringBuilder(33)) != 0) return null;
        try
        {
            if (RmRegisterResources(session, (uint)paths.Length, paths, 0, 0, 0, 0) != 0) return null;
            uint count = 0, reasons = 0;
            RmGetList(session, out var needed, ref count, null, ref reasons);
            if (needed == 0) return null;
            var list = new RmProcess[needed + 2];
            count = (uint)list.Length;
            return RmGetList(session, out _, ref count, list, ref reasons) == 0 && count > 0 ? NameOf(list[0]) : null;
        }
        finally { RmEndSession(session); }
    }
}
