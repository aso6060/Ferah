using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace Ferah;

public sealed partial record Maintenance(string Id, string Name, string Info, string Button, string Question, string About, bool Admin = true)
{
    const string Flag = "--bakim", GoBack = "noktaya-don";

    public static IEnumerable<Maintenance> All()
    {
        yield return new("nokta", "Geri yükleme noktası oluştur", "Bir şey bozulursa Windows ayarlarını bugüne döndürürsün", "Oluştur",
            "Windows'un şu anki ayarları, sürücüleri ve kayıtları saklanacak. Birkaç dakika sürebilir.",
            "Birkaç dakika sürebilir\nWindows ayarlarını değiştirmeden, sürücü kurmadan veya program kaldırmadan önce oluştur. Fotoğraf ve belgelerini yedeklemez, silinen dosyaları geri getirmez. Diskte biraz yer kullanır, eski noktaları Windows kendisi siler.");
        yield return new(GoBack, "Eski bir noktaya dön", "Windows'un geri yükleme penceresini açar", "Aç", "",
            "Bilgisayar yeniden başlar, önce işini kaydet\nAçılan pencerede tarihi sen seçersin. O tarihten sonra kurduğun programlar ve sürücüler gidebilir. Fotoğraf ve belgelerin silinmez.", Admin: false);
        if (HibernationSize() is > 0 and var size)
            yield return new("uyku-kapat", "Hazırda bekletme dosyasını kaldır", $"{Text.Size(size)} yer açar", "Kaldır",
                "Bilgisayarın \"Hazırda beklet\" ve \"Hızlı başlatma\" özellikleri kapanır; normal uyku çalışmaya devam eder. Pil tamamen biterse uykudaki açık işler kaybolur. Buradan geri açabilirsin.",
                "Birkaç saniye sürer\nDiskte birkaç GB açar. \"Hazırda beklet\" ve hızlı başlatma kapanır, bilgisayar biraz yavaş açılabilir. Pil biterse uykudaki kaydedilmemiş işler kaybolur. Geri açabilirsin.");
        else if (HibernationOff())
            yield return new("uyku-ac", "Hazırda bekletmeyi geri aç", "Hızlı başlatma da geri gelir, diskte birkaç GB kullanır", "Aç", "Windows hazırda bekletme dosyasını yeniden oluşturacak.",
                "Birkaç saniye sürer\n\"Hazırda beklet\" ve hızlı başlatma geri gelir. Windows diskinde birkaç GB yer kaplar; diskin dolmak üzereyse açma.");
        yield return new("onar", "Windows dosyalarını onar", "Bozulan sistem dosyalarını bulur ve düzeltir", "Onar", "Windows'un DISM ve SFC araçları çalışacak. 10-40 dakika sürebilir, bu sırada bilgisayarı kullanabilirsin.",
            "10-40 dakika sürebilir\nWindows'ta hata, çökme veya açılmayan bölümler varsa kullan; sorun yoksa gerekmez. İnternet ister. Bitene kadar bilgisayarı kapatma, dizüstünü prize tak. Dosyalarına dokunmaz.");
        yield return new("optimize", "Diskleri optimize et", "SSD için TRIM, HDD için birleştirme", "Başlat", "Windows her disk için uygun işlemi kendisi seçer. SSD'de birkaç dakika, HDD'de saatler sürebilir.",
            "SSD'de birkaç dakika, HDD'de saatler sürebilir\nWindows bunu zaten düzenli yapar, sık sık çalıştırman gerekmez. Sürerken disk yavaşlar; oyun oynarken başlatma ve bilgisayarı kapatma. Dosyaların silinmez.");
        yield return new("dns", "İnternet adres önbelleğini temizle", "Açılmayan sitelerde işe yarar", "Temizle", "",
            "Hemen biter\nYalnızca bazı siteler açılmıyorsa işe yarar, interneti hızlandırmaz. Geçmişin ve şifrelerin silinmez.", Admin: false);
    }

    public bool OpensWindow => Id == GoBack;

    public string Result => Id switch
    {
        "nokta" or "nokta-ac" => "Geri yükleme noktası hazır. Gerekirse \"Eski bir noktaya dön\" ile kullanırsın, listede adı Ferah.",
        "uyku-kapat" => "Hazırda bekletme kapandı, diskte yer açıldı.",
        "uyku-ac" => "Hazırda bekletme ve hızlı başlatma geri açıldı.",
        "onar" => "Kontrol bitti. Bozuk dosya bulunduysa onarıldı.",
        "optimize" => "Diskler hazır. SSD'de birkaç saniye sürmesi normaldir.",
        "dns" => "Önbellek temizlendi. Açılmayan siteyi yeniden dene.",
        _ => "Tamamlandı."
    };

    public async Task<int?> RunAsync(IProgress<CareStep> progress)
    {
        if (OpensWindow)
        {
            try { using var window = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "rstrui.exe")) { UseShellExecute = true }); return 0; }
            catch (Win32Exception x) { return x.NativeErrorCode == 1223 ? null : 1; }
        }
        if (!Admin) return DnsFlushResolverCache() ? 0 : 1;
        var info = new ProcessStartInfo(Environment.ProcessPath!) { UseShellExecute = true, Verb = "runas" };
        info.ArgumentList.Add(Flag);
        info.ArgumentList.Add(Id);
        var channel = Guid.NewGuid();
        info.ArgumentList.Add(channel.ToString());
        using var stop = new CancellationTokenSource();
        var listening = HelperPipe.ListenAsync(channel, progress, stop.Token);
        try
        {
            using var p = await Task.Run(() => Process.Start(info)!);
            await p.WaitForExitAsync();
            await Task.WhenAny(listening, Task.Delay(1000));
            return p.ExitCode;
        }
        catch (Win32Exception) { return null; }
        finally { stop.Cancel(); }
    }

    public static int? TryRunElevated(string[] args)
    {
        if (args.Length is not (2 or 3) || args[0] != Flag) return null;
        if (args.Length == 3) HelperPipe.Connect(args[2]);
        return args[1] switch
        {
            "nokta" => RestorePoint.Run(enable: false),
            "nokta-ac" => RestorePoint.Run(enable: true),
            "uyku-kapat" => Run("powercfg.exe", "/hibernate off"),
            "uyku-ac" => Run("powercfg.exe", "/hibernate on"),
            "onar" => Run("Dism.exe", "/Online /Cleanup-Image /RestoreHealth /NoRestart", "1/2 Windows'un onarım deposu") is var dism and not (0 or 3010) ? dism : Run("sfc.exe", "/scannow", "2/2 Windows dosyaları"),
            "optimize" => OptimizeAll(),
            _ => 1
        };
    }

    static int OptimizeAll()
    {
        var worst = 0;
        foreach (var drive in DiskScan.FixedDrives())
            if (Run("defrag.exe", $"{drive.TrimEnd('\\')} /O /U", $"{drive.TrimEnd('\\')} diski") is var code and not 0) worst = code;
        return worst;
    }

    static int Run(string tool, string arguments, string? step = null)
    {
        if (step is not null) HelperPipe.Step(step);
        using var p = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, tool), arguments) { UseShellExecute = false, CreateNoWindow = true, RedirectStandardOutput = true })!;
        var output = p.StandardOutput.BaseStream;
        var buffer = new byte[4096];
        var tail = "";
        var last = -1;
        for (int n; (n = output.Read(buffer, 0, buffer.Length)) > 0;)
        {
            tail += Encoding.Latin1.GetString(buffer, 0, n).Replace("\0", "");
            if (PercentText().Matches(tail) is { Count: > 0 } found && int.Parse(found[^1].Groups[1].Success ? found[^1].Groups[1].Value : found[^1].Groups[2].Value) is <= 100 and var now && now != last)
                HelperPipe.Percent(last = now);
            if (tail.Length > 64) tail = tail[^64..];
        }
        p.WaitForExit();
        if (step is not null) HelperPipe.Finished(step, p.ExitCode is 0 or 3010);
        return p.ExitCode;
    }

    [GeneratedRegex(@"(?<!\d)(\d{1,3})(?:[.,]\d+)?\s?%|%\s?(\d{1,3})(?!\d)")]
    private static partial Regex PercentText();

    static long HibernationSize()
    {
        try
        {
            return new DirectoryInfo(Path.GetPathRoot(Environment.SystemDirectory)!)
                .EnumerateFiles("hiberfil.sys", new EnumerationOptions { AttributesToSkip = 0 }).FirstOrDefault()?.Length ?? 0;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    static bool HibernationOff()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Power");
        return key?.GetValue("HibernateEnabled") is 0;
    }

    [DllImport("dnsapi.dll")]
    static extern bool DnsFlushResolverCache();
}
