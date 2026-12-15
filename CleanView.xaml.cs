using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;

namespace Ferah;

public partial class CleanView : UserControl, IPage
{
    enum Stage { Scanning, Ready, Cleaning, Done }

    readonly Engine _engine = new(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile));

    readonly CleanGroup[] _groups =
    [
        new(Category.Temp, "Geçici dosyalar", "Programların işi bitmiş dosyaları",
            "Birkaç saniye sürer\nWindows ve programların işi bitmiş geçici dosyaları. Son iki günde oluşanlara dokunulmaz. Kalıcı silinir, gerekmez.", "Önerilen"),
        new(Category.Browser, "Tarayıcı önbelleği", "Şifrelerin ve geçmişin kalır",
            "Önce tarayıcıyı kapat\nAçık tarayıcı atlanır. Şifrelerin, geçmişin ve yer imlerin kalır. Siteler ilk girişte biraz yavaş açılabilir."),
        new(Category.App, "Uygulama önbelleği", "Ayarların ve oturumların kalır",
            "Önce programları kapat\nDiscord, Spotify ve VS Code gibi programların önbelleği. Açık programlar atlanır. Programlar gerekeni yeniden oluşturur."),
        new(Category.Game, "Oyun önbelleği", "Oyunların ve kayıtların silinmez",
            "Yer darsa veya bir oyunda görüntü bozuksa sil\nEkran kartının oyunlar hızlı açılsın diye sakladığı dosyalar. Grubu seçersen yalnızca 30 gündür değişmeyenler silinir. Hâlâ oynadığın bir oyun varsa ilk açılışta bir süre takılabilir, sonra düzelir. Dosyalarda oyunun adı yazmadığı için oyun oyun ayrılamaz.", "İsteğe bağlı"),
        new(Category.Windows, "Windows ve sürücü kalıntıları", "Eski güncelleme ve kurulum dosyaları",
            "Yönetici izni isteyebilir\nEski Windows güncellemeleri, çökme kayıtları ve sürücülerin kurulumdan kalan dosyaları. Kurulu sürücülerin silinmez."),
        new(Category.Project, "Proje ve yazılım araçları", "Kodların ve sahnelerin silinmez",
            "Projelerin ilk açılışı uzun sürer\nUnreal, Unity, Adobe ve yazılım araçlarının yeniden oluşturabildiği dosyalar. Yakında açacağın projeleri seçme. Önce bu programları kapat."),
        new(Category.Bin, "Geri Dönüşüm Kutusu", "Geri alınamaz",
            "Geri alınamaz\nKutudaki her şey kalıcı silinir. İçinde geri isteyeceğin bir dosya olmadığından emin ol.")
    ];
    static readonly Category[] Slow = [Category.Game, Category.Windows, Category.Project];

    List<CleanItem> _all = [];
    string? _drive;
    Stage _stage;
    bool _opened;
    int _load;

    public CleanView()
    {
        InitializeComponent();
        foreach (var g in _groups) g.Changed = ShowReady;
        Groups.ItemsSource = _groups;
        var drives = DiskScan.FixedDrives();
        Drives.Visibility = drives.Length > 1 ? Visibility.Visible : Visibility.Collapsed;
        foreach (var (name, drive) in drives.Select(d => (d.TrimEnd('\\'), (string?)d)).Prepend(("Tüm diskler", null)))
        {
            var chip = new RadioButton { Style = (Style)FindResource("Chip"), Content = name, GroupName = "temizle-disk", IsChecked = drive is null };
            chip.Checked += (_, _) => { _drive = drive; ShowDrive(); };
            Drives.Children.Add(chip);
        }
    }

    public async void Opened()
    {
        if (_opened) return;
        _opened = true;
        await ScanAsync();
    }

    public void Invalidate() { if (_stage is Stage.Ready or Stage.Done) _opened = false; }

    async void GoClick(object sender, RoutedEventArgs e)
    {
        if (_stage == Stage.Ready && Items.Any(i => i.Selected)) await CleanAsync();
        else await ScanAsync(fresh: true);
    }

    void ExpandClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is CleanGroup g) g.Expanded = !g.Expanded;
    }

    void MoreClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is CleanGroup g) g.ToggleFull();
    }

    void RowOpen(object sender, MouseButtonEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not CleanRow row) return;
        var item = row.Items.MaxBy(i => i.Bytes)!;
        try { Process.Start("explorer.exe", item.Category == Category.Bin ? item.Path : $"/select,\"{item.Path}\"")?.Dispose(); }
        catch (System.ComponentModel.Win32Exception) { }
    }

    async Task ScanAsync(bool fresh = false)
    {
        Enter(Stage.Scanning, "Taranıyor");
        Amount.Text = "…";
        Dial.Search();
        await LoadAsync(fresh);
        ShowReady();
    }

    bool Fits(CleanItem i) => _drive is null || i.Location.StartsWith(_drive, StringComparison.OrdinalIgnoreCase);

    IEnumerable<CleanItem> Items => _all.Where(Fits);

    void Fill(CleanGroup g) => g.Set(Items.Where(i => i.Category == g.Id));

    void ShowDrive()
    {
        foreach (var g in _groups.Where(g => g.Info != "Taranıyor…")) Fill(g);
        if (_stage is Stage.Ready or Stage.Done) ShowReady();
    }

    async Task LoadAsync(bool fresh = false)
    {
        var load = ++_load;
        _all = [];
        foreach (var g in _groups) g.Loading();
        await Task.WhenAll(_groups.Where(g => !Slow.Contains(g.Id)).Select(async g =>
        {
            ScanResult result;
            try { result = await App.RunQuietly(() => _engine.Scan(g.Id)); } catch (Exception) { result = new([], []); }
            Add(g, result);
        }));
        MainWindow.Of(this).ShowDisk();
        AddSlow(load, fresh);
    }

    void Add(CleanGroup g, ScanResult result)
    {
        _all.AddRange(result.Items);
        g.Open(result.OpenApps);
        Fill(g);
    }

    async void AddSlow(int load, bool fresh)
    {
        Dictionary<Category, ScanResult> results;
        try { results = await App.RunQuietly(() => _engine.ScanSlow(fresh)); } catch (Exception) { results = []; }
        App.Trim();
        if (load != _load) return;
        foreach (var g in _groups.Where(g => Slow.Contains(g.Id))) Add(g, results.GetValueOrDefault(g.Id) ?? new([], []));
        if (_stage == Stage.Ready) ShowReady();
    }

    void ShowReady()
    {
        if (_stage is Stage.Cleaning) return;
        long picked = 0, total = 0;
        int count = 0, all = 0;
        foreach (var i in Items)
        {
            total += i.Bytes;
            all++;
            if (i.Selected) { picked += i.Bytes; count++; }
        }
        Enter(Stage.Ready, count > 0 ? "temizlenecek" : all > 0 ? "Hiçbir şey seçili değil" : "Temizlenecek bir şey yok");
        Amount.Text = Text.Size(picked);
        Dial.MoveTo(total == 0 ? 0 : (double)picked / total);
        Go.Content = count > 0 ? "Temizle" : "Tekrar tara";
    }

    async Task CleanAsync()
    {
        var chosen = Items.Where(i => i.Selected).ToArray();
        if (chosen.Any(i => i.Category == Category.Bin) && !await MainWindow.Of(this).AskAsync("Geri Dönüşüm Kutusu da boşaltılsın mı?",
            $"Kutudaki {chosen.Where(i => i.Category == Category.Bin).Sum(i => i.Files):N0} öğe kalıcı silinecek, geri alınamaz.", "Temizle")) return;
        long expected = Math.Max(1, chosen.Sum(i => i.Bytes)), done = 0;
        Enter(Stage.Cleaning, "temizlendi");

        void Draw()
        {
            var now = Interlocked.Read(ref done);
            Amount.Text = Text.Size(now);
            Dial.MoveTo(Math.Clamp((double)now / expected, 0.01, 1));
        }
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(50), DispatcherPriority.Render, (_, _) => Draw(), Dispatcher);
        var freed = await Task.Run(() =>
        {
            long total = 0;
            foreach (var item in chosen)
            {
                if (item.Admin is not null) continue;
                try { total += Engine.Clean(item, n => Interlocked.Add(ref done, n)); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            }
            return total;
        });
        timer.Stop();

        var denied = false;
        if (chosen.Select(i => i.Admin).OfType<string>().ToArray() is { Length: > 0 } admin)
        {
            Caption.Text = "Windows temizleniyor, uzun sürebilir";
            var deep = await DeepClean.RunAsync(admin);
            denied = deep is null;
            freed += deep ?? 0;
        }

        await LoadAsync();
        Enter(Stage.Done, denied ? "temizlendi, Windows için izin verilmedi" : freed > 0 ? "temizlendi" : "Dosyalar kullanımda, silinemedi");
        Amount.Text = Text.Size(freed);
        Dial.MoveTo(freed > 0 ? 1 : 0);
        Go.Content = "Tekrar tara";
    }

    void Enter(Stage stage, string caption)
    {
        _stage = stage;
        Caption.Text = caption;
        var busy = stage is Stage.Scanning or Stage.Cleaning;
        if (busy) Go.Content = stage == Stage.Scanning ? "Taranıyor…" : "Temizleniyor…";
        Go.IsEnabled = Groups.IsEnabled = Drives.IsEnabled = !busy;
    }
}
