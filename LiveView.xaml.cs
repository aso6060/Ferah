using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace Ferah;

public sealed class LiveCard(string title) : INotifyPropertyChanged
{
    public static readonly Brush Calm = Levels.Good, Warm = Levels.Low, Hot = Levels.Bad, None = Solid("#96AAAE");
    static Brush Solid(string color) { var b = (Brush)new BrushConverter().ConvertFromString(color)!; b.Freeze(); return b; }

    public string Title => title;
    public string Use { get; private set; } = "…";
    public double Level { get; private set; }
    public string Detail { get; private set; } = "";
    public Brush Color { get; private set; } = Levels.Good;
    public string Heat { get; private set; } = "";
    public Brush HeatColor { get; private set; } = None;

    public void Set(string use, double level, string detail)
    {
        (Use, Level, Detail, Color) = (use, level, detail, Levels.Of(Levels.Load(level)));
        PropertyChanged?.Invoke(this, new(null));
    }

    public void SetHeat(int? heat, int warm, int hot) =>
        (Heat, HeatColor) = heat is not { } h ? ("", None) : ($"{h}°C{(h >= hot ? " çok sıcak" : h >= warm ? " sıcak" : "")}", h >= hot ? Hot : h >= warm ? Warm : Calm);

    public event PropertyChangedEventHandler? PropertyChanged;
}

public sealed record TopRow(string Name, string Cpu, string Memory, string Transfer);

public partial class LiveView : UserControl, IPage
{
    static readonly TimeSpan Every = TimeSpan.FromSeconds(1.5);
    const int TopCount = 5;
    const int Lasting = 4;
    const int CpuHot = 95, GpuHot = 88;
    const string Windows = "Windows";

    readonly ObservableCollection<LiveCard> _cards = [];
    readonly Dictionary<string, LiveCard> _byKey = [];
    readonly Dictionary<string, int> _seen = [];
    readonly Dictionary<string, string> _names = new(StringComparer.OrdinalIgnoreCase)
    {
        ["MsMpEng"] = "Windows Defender", ["explorer"] = "Dosya Gezgini", ["Taskmgr"] = "Görev Yöneticisi", ["powershell"] = "PowerShell", ["cmd"] = "Komut İstemi", ["notepad"] = "Not Defteri", ["System"] = Windows, ["svchost"] = Windows, ["dwm"] = Windows, ["Memory Compression"] = Windows, ["Secure System"] = Windows,
        ["Registry"] = Windows, ["csrss"] = Windows, ["smss"] = Windows, ["wininit"] = Windows, ["winlogon"] = Windows, ["services"] = Windows, ["lsass"] = Windows, ["LsaIso"] = Windows, ["fontdrvhost"] = Windows,
        ["SearchIndexer"] = Windows, ["spoolsv"] = Windows, ["audiodg"] = Windows, ["WmiPrvSE"] = Windows, ["TiWorker"] = "Windows Update", ["TrustedInstaller"] = "Windows Update"
    };
    bool _running;

    public LiveView()
    {
        InitializeComponent();
        Cards.ItemsSource = _cards;
    }

    bool Watching => IsVisible && Window.GetWindow(this) is { WindowState: not WindowState.Minimized };

    public async void Opened()
    {
        if (_running) return;
        _running = true;
        Sensors? sensors = null;
        var failed = false;
        _seen.Clear();
        try
        {
            sensors = await Task.Run(() => new Sensors());
            await Task.Delay(600);
            while (IsVisible)
            {
                if (Watching)
                {
                    var (state, free) = await Task.Run(() => (Named(sensors.Read()), FreeSpace()));
                    Show(state, free);
                }
                await Task.Delay(Every);
            }
        }
        catch (Exception)
        {
            failed = true;
            (Verdict.Text, Advice.Text, Info.Text) = ("Ölçüm yapılamadı", "Bilgisayarı yeniden başlatıp tekrar dene.", "Windows sayaçları okunamadı.");
            Dot.Fill = LiveCard.None;
        }
        finally
        {
            if (sensors is not null) await Task.Run(sensors.Dispose);
            _running = false;
        }
        if (IsVisible && !failed) Opened();
    }

    static string SystemDrive => Path.GetPathRoot(Environment.SystemDirectory)!;
    static long FreeSpace() => new DriveInfo(SystemDrive).AvailableFreeSpace;
    static readonly long Total = new DriveInfo(SystemDrive).TotalSize;

    LiveState Named(LiveState s) => s with
    {
        Processes = [.. s.Processes.GroupBy(p => NameOf(p.Name)).Select(g => new ProcessState(g.Key, g.Sum(p => p.Cpu), g.Sum(p => p.Memory), g.Sum(p => p.Transfer)))]
    };

    string NameOf(string process)
    {
        if (_names.TryGetValue(process, out var known)) return known;
        string? name = null;
        foreach (var p in Process.GetProcessesByName(process))
            using (p)
                try
                {
                    if (name is not null || p.MainModule?.FileName is not { } file) continue;
                    name = file.StartsWith(Environment.GetFolderPath(Environment.SpecialFolder.Windows) + "\\", StringComparison.OrdinalIgnoreCase) ? Windows : FileVersionInfo.GetVersionInfo(file).FileDescription?.Trim();
                }
                catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException) { }
        return _names[process] = string.IsNullOrEmpty(name) ? process : name;
    }

    LiveCard Card(string key, string title)
    {
        if (_byKey.TryGetValue(key, out var card)) return card;
        _cards.Add(card = _byKey[key] = new(title));
        return card;
    }

    static string Speed(double bytes) => bytes >= 1 << 20 ? $"{bytes / (1 << 20):0.0} MB/sn" : $"{bytes / 1024:0} KB/sn";
    static string Work(double percent) => percent >= 90 ? "Sonuna kadar çalışıyor" : percent >= 50 ? "Yoğun çalışıyor" : percent >= 15 ? "Çalışıyor" : "Rahat";

    void Show(LiveState s, long free)
    {
        var card = Card("cpu", "İşlemci");
        card.SetHeat(s.CpuHeat, 85, CpuHot);
        card.Set($"%{s.Cpu:0}", s.Cpu, Work(s.Cpu));

        foreach (var (g, i) in s.Gpus.Select((g, i) => (g, i)))
        {
            card = Card("gpu" + i, "Ekran kartı");
            card.SetHeat(g.Heat, 80, GpuHot);
            card.Set($"%{g.Use:0}", g.Use, Work(g.Use));
        }

        var memory = 100.0 * s.MemoryUsed / s.MemoryTotal;
        Card("ram", "RAM").Set($"%{memory:0}", memory, $"{Text.Size(s.MemoryTotal - s.MemoryUsed)} boş");

        foreach (var d in s.Disks)
        {
            card = Card("disk" + d.Number, $"Disk {d.Letters}");
            card.SetHeat(d.Heat, 60, 70);
            card.Set(Speed(d.BytesPerSecond), d.Use, Work(d.Use));
        }

        Card("net", "İnternet").Set(Speed(s.Down), Math.Min(100, s.Down / (12.5 * (1 << 20)) * 100), $"Yükleme {Speed(s.Up)}");

        Tops.ItemsSource = s.Processes.OrderByDescending(p => p.Cpu / 50 + (double)p.Memory / s.MemoryTotal + p.Transfer / (100 << 20)).Take(TopCount)
            .Select(p => new TopRow(p.Name, $"%{p.Cpu:0}", Text.Size(p.Memory), p.Transfer >= 10 << 10 ? Speed(p.Transfer) : "–")).ToList();

        Judge(s, memory, free);

        var up = TimeSpan.FromMilliseconds(Environment.TickCount64);
        Info.Text = "Bilgisayar " + (up.Days > 0 ? $"{up.Days} gün {up.Hours} saattir" : up.Hours > 0 ? $"{up.Hours} saat {up.Minutes} dakikadır" : $"{up.Minutes} dakikadır") + " açık"
            + (up.Days >= 7 ? ". Yeniden başlatmak iyi gelir." : "");
    }

    void Judge(LiveState s, double memory, long free)
    {
        string Top(Func<ProcessState, double> by, bool windows = true) => s.Processes.Where(p => p.Name != "Ferah" && (windows || p.Name != Windows)).MaxBy(by)?.Name ?? Windows;
        var busy = s.Disks.Where(d => d.Use >= 90).MaxBy(d => d.Use);
        (string Key, bool On, string Title, string Advice)[] problems =
        [
            ("cpuheat", s.CpuHeat >= CpuHot, "İşlemci çok ısındı", $"En çok {Top(p => p.Cpu)} yoruyor. Havalandırmanın önü açık mı, bak."),
            ("gpuheat", s.Gpus.Any(g => g.Heat >= GpuHot), "Ekran kartı çok ısındı", "Oyunun grafik ayarlarını düşür veya havalandırmanın önünü aç."),
            ("ram", memory >= 90, "RAM dolmak üzere", $"En çok {Top(p => p.Memory, false)} kullanıyor. Kullanmadığın programları kapat."),
            ("cpu", s.Cpu >= 90, "İşlemci sonuna kadar çalışıyor", $"En çok {Top(p => p.Cpu)} kullanıyor. Donma varsa onu kapat."),
            ("disk", busy is not null, $"Disk {busy?.Letters} çok yoğun", $"En çok {Top(p => p.Transfer)} okuyup yazıyor. Bitince bilgisayar rahatlar."),
            ("space", Levels.Space(free, Total) == Ferah.Level.Bad, $"{SystemDrive.TrimEnd('\\')} diskinde az yer kaldı", $"{Text.Size(free)} boş. Temizle ve Dosyalarım sekmelerinden yer açabilirsin.")
        ];
        foreach (var p in problems) _seen[p.Key] = p.On ? _seen.GetValueOrDefault(p.Key) + 1 : 0;
        var found = problems.Where(p => _seen[p.Key] >= (p.Key == "space" ? 1 : Lasting)).ToArray();
        var (title, advice) = found.Length > 0 ? (found[0].Title, found[0].Advice)
            : ("Her şey yolunda", s.CpuHeat is null && s.Gpus.All(g => g.Heat is null) ? "Bilgisayar rahat çalışıyor." : "Sıcaklık normal, bilgisayar rahat çalışıyor.");
        Dot.Fill = found.Length == 0 ? LiveCard.Calm : found[0].Key is "cpuheat" or "gpuheat" or "ram" or "space" ? LiveCard.Hot : LiveCard.Warm;
        if (Verdict.Text != title) Verdict.Text = title;
        if (Advice.Text != advice) Advice.Text = advice;
    }
}
