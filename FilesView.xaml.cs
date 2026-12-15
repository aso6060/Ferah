using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Ferah;

public partial class FilesView : UserControl, IPage
{
    enum Mode { Downloads, Big, Copies }

    const string Hint = "Hiçbir dosya kendiliğinden seçilmez. Klasör düğmesi dosyanın yerini açar.";
    const long BigSize = 50 << 20;

    List<FileRow>? _downloads, _rows;
    List<FileRow> _shown = [];
    List<List<FileRow>>? _copies;
    Mode _mode = Mode.Downloads;
    FileKind[]? _kinds;
    string? _drive;
    readonly bool _manyDrives;
    CancellationTokenSource? _work;
    bool _opened, _bulk;
    string? _target;
    FileRow? _last;

    public FilesView()
    {
        InitializeComponent();
        AddChips(Views, "v", [("İndirilenler", Mode.Downloads), ("Büyük dosyalar", Mode.Big), ("Kopya dosyalar", Mode.Copies)], m => _mode = m);
        AddChips<FileKind[]?>(Types, "t", [("Hepsi", null), ("Fotoğraf, video, ses", [FileKind.Image, FileKind.Video, FileKind.Audio]), ("Belge", [FileKind.Document]), ("Kurulum, arşiv", [FileKind.Archive])], k => _kinds = k);
        var drives = DiskScan.FixedDrives();
        AddChips(Drives, "d", [("Tüm diskler", (string?)null), .. drives.Select(d => (d.TrimEnd('\\'), (string?)d))], d => _drive = d);
        _manyDrives = drives.Length > 1;
        Describe();
    }

    void Describe()
    {
        Status.Text = Hint;
        Drives.Visibility = _manyDrives && _mode != Mode.Downloads ? Visibility.Visible : Visibility.Collapsed;
        About.Text = _mode switch
        {
            Mode.Downloads => "Yeşil olanlar gereksiz, kalanı senin dosyan\nİndirilenler klasörünün içi tek tek ayrılır: eski kurulum dosyaları, yarım kalan indirmeler ve zaten klasöre çıkardığın zip'ler yeşildir. Fotoğraf, belge ve klasörlerine \"Senin dosyan\" yazar, onları yalnızca sen seçebilirsin.",
            Mode.Big => "Silmeden önce dosyaya bak\n50 MB'tan büyük dosyaların ve 1 GB'tan büyük klasörler, en büyükler üstte. Gözden uzak klasörler de (AppData, ProgramData) burada: önbellekler yeşil, programların verileri \"Dikkat\" yazar. Windows, kurulu program ve oyun klasörleri burada görünmez; onlar için Program Kaldır'a bak.",
            _ => "Çok dosyan varsa uzun sürebilir\nDosyaların içeriği tek tek karşılaştırılır, bu sırada disk çalışır. İstediğinde durdurabilirsin. Her gruptan en az bir kopya hep kalır."
        };
    }

    void AddChips<T>(Panel panel, string group, (string Name, T Value)[] chips, Action<T> pick)
    {
        foreach (var (name, value) in chips)
        {
            var chip = new RadioButton { Style = (Style)FindResource("Chip"), Content = name, GroupName = group, IsChecked = panel.Children.Count == 0 };
            chip.Checked += async (_, _) => { pick(value); await ShowAsync(); };
            panel.Children.Add(chip);
        }
    }

    public async void Opened()
    {
        if (_opened) return;
        _opened = true;
        await ShowAsync();
    }

    async void ScanClick(object sender, RoutedEventArgs e)
    {
        if (_work is not null) { _work.Cancel(); return; }
        if (_mode == Mode.Downloads) _downloads = null;
        else _rows = null;
        _copies = null;
        await ShowAsync();
    }

    async Task RunAsync(Func<string> progress, Func<CancellationToken, Task> work)
    {
        _work = new();
        Scan.Content = "Durdur";
        Filters(false);
        Items.ItemsSource = null;
        Info.Text = Empty.Text = progress();
        var timer = new DispatcherTimer(TimeSpan.FromMilliseconds(200), DispatcherPriority.Normal, (_, _) => Info.Text = Empty.Text = progress(), Dispatcher);
        try { await work(_work.Token); }
        catch (OperationCanceledException) { }
        finally
        {
            timer.Stop();
            _work.Dispose();
            _work = null;
            Scan.Content = "Yeniden tara";
            App.Trim();
            Filters(true);
        }
    }

    void Filters(bool on) => Views.IsEnabled = Types.IsEnabled = Drives.IsEnabled = on;

    async Task<bool> LoadAsync()
    {
        if (_mode == Mode.Downloads)
        {
            if (_downloads is not null) return true;
            if (Downloads.Folder() is not { } folder) { _downloads = []; return true; }
            var seen = 0;
            await RunAsync(() => $"İndirilenler ayrılıyor… {Volatile.Read(ref seen):N0} öğeye bakıldı", async cancel =>
                _downloads = await App.RunQuietly(() => Downloads.List(folder, Programs.InstallFolders(), n => Interlocked.Add(ref seen, n), cancel)));
            foreach (var r in _downloads ?? []) r.PropertyChanged += RowChanged;
            return _downloads is not null;
        }
        if (_rows is null)
        {
            var seen = 0;
            await RunAsync(() => $"Diskler taranıyor… {Volatile.Read(ref seen):N0} dosyaya bakıldı", async cancel =>
            {
                var installed = await Task.Run(Programs.InstallFolders);
                var folders = App.RunQuietly(() => BigFolders.Find(installed, n => Interlocked.Add(ref seen, n), cancel));
                var parts = await Task.WhenAll(DiskScan.FixedDrives().Select(d => App.RunQuietly(() => DiskScan.Scan(d, installed, n => Interlocked.Add(ref seen, n), cancel))));
                List<FileRow> rows = [.. parts.SelectMany(p => p), .. await folders];
                cancel.ThrowIfCancellationRequested();
                DiskScan.DiscountBulkReads(rows);
                foreach (var r in rows) r.PropertyChanged += RowChanged;
                _rows = rows;
            });
            if (_rows is null) return false;
        }
        if (_mode == Mode.Copies && _copies is null)
        {
            long read = 0, total = 0;
            await RunAsync(() => total == 0 ? "Aynı olabilecek dosyalar ayıklanıyor…" : $"İçerikler karşılaştırılıyor… {Text.Size(Volatile.Read(ref read))} / {Text.Size(Volatile.Read(ref total))}",
                async cancel => _copies = await Task.Run(() => DiskScan.FindCopies(_rows, (a, b) => { Volatile.Write(ref total, b); Volatile.Write(ref read, a); }, cancel)));
            return _copies is not null;
        }
        return true;
    }

    async Task ShowAsync()
    {
        if (_work is not null || !_opened) return;
        ClearSelection();
        _shown = [];
        UpdateSelection();
        Describe();
        if (!await LoadAsync())
        {
            Info.Text = "Durduruldu.";
            Empty.Text = "Baştan başlatmak için \"Yeniden tara\"ya bas.";
            UpdateSelection();
            return;
        }

        bool Fits(FileRow r) => (_kinds is null || _kinds.Contains(r.Kind)) && (_mode == Mode.Downloads || _drive is null || r.Path.StartsWith(_drive, StringComparison.OrdinalIgnoreCase));
        if (_mode == Mode.Downloads)
        {
            _shown = [.. _downloads!.Where(Fits).OrderBy(r => r.Risk!.Level).ThenByDescending(r => r.Size)];
            var safe = _shown.Where(r => r.Risk!.Level == RiskLevel.Safe).ToList();
            Info.Text = $"{safe.Count:N0} gereksiz ({Text.Size(safe.Sum(r => r.Size))}) · {_shown.Count - safe.Count:N0} tanesi senin dosyan ({Text.Size(_shown.Sum(r => r.Size) - safe.Sum(r => r.Size))})";
        }
        else if (_mode == Mode.Copies)
        {
            var groups = _copies!.Where(g => g.Count > 1 && g.Any(Fits)).OrderByDescending(g => g[0].Size * (g.Count - 1)).ToList();
            for (var i = 0; i < groups.Count; i++)
                foreach (var r in groups[i])
                {
                    r.Shaded = i % 2 == 1;
                    r.Risk = r == groups[i][0] ? Verdict.Yours("Kalması önerilen kopya.") : Verdict.Safe("Birebir aynısı başka yerde duruyor.");
                    r.Detail = (r == groups[i][0] ? $"{groups[i].Count} kopyadan kalması önerilen" : "Aynısından var") + $" · {r.Folder}";
                }
            _shown = [.. groups.SelectMany(g => g.Where(Fits))];
            Info.Text = groups.Count == 0 ? "Fazladan kopya bulunamadı" : $"{groups.Count:N0} dosyanın fazladan kopyası var · {Text.Size(groups.Sum(g => g[0].Size * (g.Count - 1)))} boşa gidiyor";
        }
        else
        {
            var downloads = Downloads.Folder() is { } folder ? folder + "\\" : null;
            _shown = [.. _rows!.Where(r => r.Size >= BigSize && Fits(r) && (downloads is null || !r.Path.StartsWith(downloads, StringComparison.OrdinalIgnoreCase))).OrderByDescending(r => r.Size)];
            foreach (var r in _shown)
            {
                r.Shaded = false;
                if (r.OnDisk) { r.Detail = $"Klasör · {r.Files:N0} dosya · {r.Path}"; continue; }
                r.Risk = Verdict.Yours("Windows'un veya kurulu bir programın parçası değil; gerekli mi, sen bilirsin.");
                r.Detail = $"{(r.ReadInBulk ? "Son değişiklik" : "Son kullanım")} {r.Used.ToLocalTime():d MMM yyyy} · {r.Folder}";
            }
            var outer = _shown.Where(r => r.IsFolder).Select(r => r.Path + "\\").ToList();
            var total = _shown.Where(r => !outer.Any(o => r.Path.StartsWith(o, StringComparison.OrdinalIgnoreCase))).Sum(r => r.Size);
            Info.Text = $"{_shown.Count(r => !r.IsFolder):N0} dosya, {_shown.Count(r => r.IsFolder):N0} klasör · {Text.Size(total)} · İndirilenler hariç";
        }
        Items.ItemsSource = _shown;
        Empty.Text = _shown.Count > 0 ? "" : _mode == Mode.Copies && _copies!.Count == 0
            ? $"Birebir aynı dosya yok.\n{_rows!.Count:N0} fotoğraf, video, belge ve arşive bakıldı.\nOyun, program ve proje klasörleri karşılaştırılmaz, oradakileri silmek programı bozar."
            : "Burada dosya yok.";
        UpdateSelection();
    }

    void Forget(HashSet<FileRow> gone)
    {
        if (gone.Count == 0) return;
        if (_mode == Mode.Downloads)
        {
            _downloads!.RemoveAll(gone.Contains);
            _rows = null;
            _copies = null;
            return;
        }
        _rows!.RemoveAll(gone.Contains);
        _downloads = null;
        if (_mode == Mode.Big) _copies = null;
        else foreach (var g in gone.Select(r => r.Copies).OfType<List<FileRow>>().Distinct()) g.RemoveAll(gone.Contains);
    }

    void ClearSelection()
    {
        _bulk = true;
        foreach (var r in _shown) r.Selected = false;
        _bulk = false;
    }

    void RowChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (_bulk || e.PropertyName != nameof(FileRow.Selected)) return;
        var row = (FileRow)sender!;
        if (row is { Selected: true, Risk.Level: RiskLevel.Stop })
        {
            Dispatcher.BeginInvoke(() =>
            {
                row.Selected = false;
                Status.Text = $"{row.Name}: {row.Risk.Why}";
            });
            return;
        }
        if (_mode == Mode.Copies && row.Selected && row.Copies!.All(c => c.Selected))
        {
            Dispatcher.BeginInvoke(() =>
            {
                row.Selected = false;
                Status.Text = "Bu dosyanın en az bir kopyası kalmalı.";
            });
            return;
        }
        UpdateSelection();
    }

    void UpdateSelection()
    {
        var picked = _shown.Where(r => r.Selected).ToList();
        Delete.IsEnabled = picked.Count > 0 && _work is null;
        Delete.Content = picked.Count > 0 ? $"Sil · {Text.Size(picked.Sum(r => r.Size))}" : "Sil";
        Status.Text = picked.Count > 0 ? $"{picked.Count:N0} öğe seçili" : Hint;
        _target = picked.Count > 0 && _mode != Mode.Copies && _work is null && !picked.Any(r => r.IsFolder) ? Mover.BestDrive(picked.Select(r => r.Path)) : null;
        MoveOut.Visibility = _target is null ? Visibility.Collapsed : Visibility.Visible;
        MoveOut.Content = $"{_target?.TrimEnd('\\')} diskine taşı";
        var open = _shown.Where(r => r.Risk?.Level != RiskLevel.Stop).ToList();
        PickBar.Visibility = open.Count > 0 && _work is null ? Visibility.Visible : Visibility.Collapsed;
        PickAll.Visibility = _mode == Mode.Copies ? Visibility.Collapsed : Visibility.Visible;
        PickAll.IsChecked = open.Count > 0 && picked.Count == open.Count;
        PickExtra.Visibility = _shown.Any(Extra) ? Visibility.Visible : Visibility.Collapsed;
        PickExtra.Content = _mode == Mode.Copies ? "Fazla kopyaları seç" : "Gereksizleri seç";
    }

    bool Extra(FileRow r) => _mode switch { Mode.Copies => r != r.Copies![0], Mode.Downloads => r.Risk!.Level == RiskLevel.Safe, _ => false };

    void PickExtraClick(object sender, RoutedEventArgs e)
    {
        _bulk = true;
        foreach (var r in _shown) r.Selected = Extra(r);
        _bulk = false;
        UpdateSelection();
    }

    void PickAllClick(object sender, RoutedEventArgs e)
    {
        var on = PickAll.IsChecked == true;
        _bulk = true;
        foreach (var r in _shown) r.Selected = on && r.Risk?.Level != RiskLevel.Stop;
        _bulk = false;
        UpdateSelection();
    }

    void RowClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not FileRow row) return;
        int from = _last is null ? -1 : _shown.IndexOf(_last), to = _shown.IndexOf(row);
        _last = row;
        if (from < 0 || to < 0 || _mode == Mode.Copies || !Keyboard.Modifiers.HasFlag(ModifierKeys.Shift)) return;
        var on = row.Selected;
        _bulk = true;
        foreach (var r in _shown[Math.Min(from, to)..(Math.Max(from, to) + 1)]) r.Selected = on && r.Risk?.Level != RiskLevel.Stop;
        _bulk = false;
        UpdateSelection();
    }

    void ItemOpen(object sender, MouseButtonEventArgs e) => Locate(sender);
    void LocateClick(object sender, RoutedEventArgs e) => Locate(sender);

    void Locate(object sender)
    {
        if (((FrameworkElement)sender).DataContext is not FileRow r) return;
        if (!File.Exists(r.Path) && !Directory.Exists(r.Path)) { Status.Text = $"{r.Name} artık yerinde yok."; return; }
        try { Process.Start("explorer.exe", $"/select,\"{r.Path}\"")?.Dispose(); }
        catch (Win32Exception) { Status.Text = "Konum açılamadı."; }
    }

    async void MoveClick(object sender, RoutedEventArgs e)
    {
        var window = MainWindow.Of(this);
        var picked = _shown.Where(r => r.Selected && r.Risk?.Level != RiskLevel.Stop).ToList();
        if (_target is not { } target || picked.Count == 0) return;
        var size = picked.Sum(r => r.Size);
        if (!Mover.Fits(target, size)) { Status.Text = $"{target.TrimEnd('\\')} diskinde yeterli yer yok."; return; }
        if (!await window.AskAsync($"{picked.Count:N0} dosya taşınsın mı?",
            $"{Text.Size(size)}, {Path.Combine(target, Mover.Folder)} klasörüne klasör düzeniyle taşınacak. Bu dosyaları kullanan bir program veya proje varsa yeni yerini göstermen gerekir.", "Taşı")) return;

        Delete.IsEnabled = MoveOut.IsEnabled = Scan.IsEnabled = Items.IsEnabled = false;
        Filters(false);
        var gone = new HashSet<FileRow>();
        foreach (var r in picked)
        {
            Status.Text = $"Taşınıyor… {gone.Count + 1:N0} / {picked.Count:N0}";
            if (await Task.Run(() => DiskScan.Unchanged(r) && Mover.Move(r.Path, target) is not null)) gone.Add(r);
        }
        Forget(gone);
        MoveOut.IsEnabled = Scan.IsEnabled = Items.IsEnabled = true;
        Filters(true);
        await ShowAsync();
        window.ShowDisk();
        Status.Text = $"{gone.Count:N0} dosya taşındı ({Text.Size(gone.Sum(r => r.Size))})." + (gone.Count < picked.Count ? $" {picked.Count - gone.Count:N0} dosya taşınamadı, yerinde duruyor." : "");
    }

    async void DeleteClick(object sender, RoutedEventArgs e)
    {
        var window = MainWindow.Of(this);
        var picked = _shown.Where(r => r.Selected && r.Risk?.Level != RiskLevel.Stop).ToList();
        var doubtful = picked.Where(r => r.Risk?.Level == RiskLevel.Caution).ToList();
        var warning = doubtful.Count == 0 ? "" : $"Dikkat: {doubtful.Count:N0} öğeden emin olunamadı.\n{string.Join("\n", doubtful.Take(3).Select(r => $"• {r.Name}: {r.Risk!.Why}"))}\n\n";
        var own = _mode == Mode.Downloads ? picked.Count(r => r.Risk?.Level == RiskLevel.Yours) : 0;
        if (own > 0) warning = $"Bunların {own:N0} tanesi gereksiz değil, senin kendi dosyan veya klasörün.\n\n" + warning;
        if (picked.Count == 0 || !await window.AskAsync($"{picked.Count:N0} öğe silinsin mi?",
            $"{warning}{Text.Size(picked.Sum(r => r.Size))} Geri Dönüşüm Kutusu'na taşınacak. Fikrini değiştirirsen oradan geri alabilirsin.", "Sil")) return;

        Delete.IsEnabled = Scan.IsEnabled = Items.IsEnabled = PickExtra.IsEnabled = false;
        Filters(false);
        Status.Text = "Taşınıyor…";
        var copies = _mode == Mode.Copies;
        List<FileRow> gone = [];
        string? error = null, busy = null;
        try
        {
            var safe = await Task.Run(() => picked.Where(r => DiskScan.Unchanged(r) && r.Proof?.Invoke() != false && (!copies || r.Copies!.Any(c => !c.Selected && DiskScan.Unchanged(c)))).ToList());
            var used = await Task.Run(() =>
            {
                var open = FileUse.UsedBy([.. safe.Where(r => !r.IsFolder).Select(r => r.Path)]);
                foreach (var r in safe.Where(r => r.IsFolder)) if (FileUse.OfFolder(r.Path) is { } name) open[r.Path] = name;
                return open;
            });
            foreach (var r in safe.Where(r => used.ContainsKey(r.Path))) busy = $" {r.Name} şu an {used[r.Path]} tarafından kullanılıyor.";
            safe = [.. safe.Where(r => !used.ContainsKey(r.Path))];
            await Recycle.MoveAsync([.. safe.Select(r => r.Path)], new WindowInteropHelper(window).Handle);
            gone = await Task.Run(() => safe.Where(r => !File.Exists(r.Path) && !Directory.Exists(r.Path)).ToList());
        }
        catch (Exception x) { error = x.Message; }

        var set = gone.ToHashSet();
        Forget(set);
        Scan.IsEnabled = Items.IsEnabled = PickExtra.IsEnabled = true;
        Filters(true);
        await ShowAsync();
        window.BinChanged();
        Status.Text = error is not null ? "Silinemedi: " + error
            : $"{gone.Count:N0} öğe Geri Dönüşüm Kutusu'nda ({Text.Size(gone.Sum(r => r.Size))})." +
              (gone.Count < picked.Count ? $" {picked.Count - gone.Count:N0} öğe silinmedi." : "") + busy +
              (gone.Count > 0 ? " Yer açmak için Temizle sekmesinden kutuyu boşalt." : "");
    }
}
