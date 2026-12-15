using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Threading;

namespace Ferah;

public partial class AppsView : UserControl, IPage
{
    List<ProgramEntry> _all = [];
    readonly List<ProgramEntry> _removing = [];
    readonly DispatcherTimer _watch = new() { Interval = TimeSpan.FromSeconds(2) };
    bool _opened, _measuring, _busy;
    DateTime _measured;

    public AppsView()
    {
        InitializeComponent();
        _watch.Tick += (_, _) => CheckRemoved();
    }

    public async void Opened()
    {
        if (_opened)
        {
            if (!_busy && _measured != default && DateTime.UtcNow - _measured > TimeSpan.FromMinutes(5)) await MeasureAsync();
            return;
        }
        _opened = true;
        Info.Text = "Yükleniyor…";
        try
        {
            _all = Sort(Prepare(await Task.Run(Programs.Classic)));
            Show();
            Locate(_all);
            var store = await Programs.StoreAsync();
            _all = Sort(_all.Concat(Prepare(store)));
            Show();
            Locate(store);
            await GamesAsync();
            await MeasureAsync();
        }
        catch (Exception) { Status.Text = "Bazı uygulamalar listelenemedi."; }
    }

    static List<ProgramEntry> Prepare(List<ProgramEntry> list)
    {
        foreach (var p in list)
            if (p.Bytes > 0 || p.Gone) p.Size.Set(p.Bytes);
            else p.Size.Set(0, ProgramSize.Measuring);
        return list;
    }

    async Task GamesAsync()
    {
        var listed = _all;
        var (extra, games) = await App.RunQuietly(() =>
        {
            var places = new Dictionary<ProgramEntry, string>(ReferenceEqualityComparer.Instance);
            ProgramSize.Locate(listed, (p, place) => places[p] = place);
            var found = Games.Find(listed, places.Values);
            return (found, listed.Where(p => Games.IsGame(p, places.GetValueOrDefault(p))).ToList());
        });
        foreach (var p in extra) p.IsGame = Games.IsGame(p, p.Folder);
        foreach (var p in games) p.IsGame = true;
        _all = Sort(_all.Concat(Prepare(extra)));
        Show();
        Locate(extra);
    }

    async void Locate(List<ProgramEntry> list) =>
        await App.RunQuietly(() => { ProgramSize.Locate(list, (p, place) => Dispatcher.BeginInvoke(() => p.Size.SetPlace(place))); return true; });

    void OpenClick(object sender, RoutedEventArgs e)
    {
        if (((FrameworkElement)sender).DataContext is not ProgramEntry { Size.Place: { } place } p) return;
        var file = File.Exists(place) ? place : File.Exists(p.Icon) && p.Icon.StartsWith(place + "\\", StringComparison.OrdinalIgnoreCase) ? p.Icon : null;
        if (file is null && !Directory.Exists(place)) { Status.Text = $"{p.Name} klasörü artık yok."; return; }
        try { System.Diagnostics.Process.Start("explorer.exe", file is null ? $"\"{place}\"" : $"/select,\"{file}\"")?.Dispose(); }
        catch (Win32Exception) { Status.Text = "Klasör açılamadı."; }
    }

    async Task MeasureAsync()
    {
        var all = _all;
        var missing = all.Where(p => !p.Gone).ToList();
        if (missing.Count == 0) return;
        _busy = true;
        try
        {
            await App.RunQuietly(() =>
            {
                ProgramSize.Fill(missing, all, (p, size, extra) => Dispatcher.BeginInvoke(() =>
                {
                    p.Size.Extra = extra;
                    p.Size.Set(size ?? 0, size switch { null => ProgramSize.Unknown, 0 => ProgramSize.Empty, _ => null });
                }), missing => Dispatcher.BeginInvoke(() =>
                {
                    _measuring = missing;
                    _all = Sort(_all);
                    Show();
                }));
                return true;
            });
        }
        finally { _measuring = _busy = false; _measured = DateTime.UtcNow; }
        await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        var sorted = Sort(_all);
        var label = Info.Text;
        if (sorted.SequenceEqual(_all, ReferenceEqualityComparer.Instance as IEqualityComparer<ProgramEntry>) && !label.Contains('…')) { App.Trim(); return; }
        _all = sorted;
        Show();
        if (Items.SelectedItem is { } picked) Items.ScrollIntoView(picked);
        App.Trim();
    }

    static List<ProgramEntry> Sort(IEnumerable<ProgramEntry> list) =>
        [.. list.OrderByDescending(p => p.Size.Bytes).ThenBy(p => p.Name, StringComparer.CurrentCultureIgnoreCase)];

    void Show()
    {
        var picked = Items.SelectedItem;
        var text = Search.Text.Trim();
        var list = _all.Where(p => OnlyGames.IsChecked == true ? p.IsGame : OnlyApps.IsChecked != true || !p.IsGame).ToList();
        Items.ItemsSource = text.Length == 0 ? list : list.Where(p => p.Name.Contains(text, StringComparison.CurrentCultureIgnoreCase)
            || p.Publisher.Contains(text, StringComparison.CurrentCultureIgnoreCase) || p.Store?.Contains(text, StringComparison.CurrentCultureIgnoreCase) == true).ToList();
        Items.SelectedItem = picked;
        Info.Text = $"{list.Count} {(OnlyGames.IsChecked == true ? "oyun" : OnlyApps.IsChecked == true ? "program" : "uygulama")} · {(_measuring ? "yeni programların boyutu ölçülüyor…" : "en çok yer kaplayanlar üstte")}";
    }

    void SearchChanged(object sender, TextChangedEventArgs e)
    {
        Hint.Visibility = Search.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        Show();
    }

    void KindChanged(object sender, RoutedEventArgs e) { if (_opened) Show(); }

    bool Removable => Items.SelectedItem is ProgramEntry { Risk: not { Level: RiskLevel.Stop } };

    void Picked(object sender, SelectionChangedEventArgs e)
    {
        Remove.IsEnabled = Removable;
        Remove.Content = Items.SelectedItem is ProgramEntry { Gone: true } ? "Listeden kaldır" : "Kaldır";
        if (Items.SelectedItem is ProgramEntry p) Status.Text = p.Gone ? $"{p.Name} zaten silinmiş, diskte yer kaplamıyor. Eski kaydını listeden kaldırabilirsin." : p.Risk is { } risk ? $"{risk.Label}: {risk.Why}"
            : p.Size.Extra >= 50L << 20 ? $"{p.Name}: oyun klasörü {Text.Size(p.Size.Bytes - p.Size.Extra)}, başka yerdeki ek verileri {Text.Size(p.Size.Extra)}" : p.Name;
    }

    async void RemoveClick(object sender, RoutedEventArgs e)
    {
        if (Items.SelectedItem is not ProgramEntry p || !Removable) return;
        if (p.Gone) { await RemoveGhostAsync(p); return; }
        if (p.Store == Games.LooseStore) { await RemoveFolderAsync(p); return; }
        if (p.Store is not null && p.UninstallCommand.Length == 0) { await RemoveInStoreAsync(p); return; }
        var body = p.StorePackage is null
            ? "Programın kendi kaldırma penceresi açılacak. Oradaki adımları tamamla."
            : "Store uygulaması verileriyle birlikte hesabından kaldırılacak.";
        if (p.Risk is { } risk) body = $"{risk.Label}: {risk.Why}\n\n{body}";
        if (!await MainWindow.Of(this).AskAsync($"{p.Name} kaldırılsın mı?", body, "Kaldır")) return;

        if (p.StorePackage is not null)
        {
            Status.Text = $"{p.Name} kaldırılıyor…";
            Remove.IsEnabled = false;
            var ok = false;
            try { ok = await Programs.RemoveStoreAsync(p.StorePackage); } catch (Win32Exception) { }
            Remove.IsEnabled = Removable;
            if (ok) await RemovedAsync(p); else Status.Text = $"{p.Name} kaldırılamadı. Açıksa kapatıp tekrar dene.";
            return;
        }
        try
        {
            var run = Programs.StartUninstaller(p);
            Status.Text = $"{p.Name} kaldırıcısı başlatıldı. Açılan pencereden devam et.";
            WatchUninstaller(p, run);
            if (!_removing.Contains(p)) _removing.Add(p);
            _watch.Start();
        }
        catch (Win32Exception x) when (x.NativeErrorCode == 1223) { Status.Text = "Yönetici izni verilmedi, kaldırılmadı."; }
        catch (Exception x) when (x is Win32Exception or FileNotFoundException) { Status.Text = $"{p.Name} için kaldırma dosyası bulunamadı. Program daha önce silinmiş olabilir."; }
    }

    async Task RemoveInStoreAsync(ProgramEntry p)
    {
        if (!await MainWindow.Of(this).AskAsync($"{p.Name} kaldırılsın mı?",
            $"Bu oyunu yalnızca {p.Store} kaldırabilir. {p.Store} açılacak: Kütüphane'de oyunu bul, yanındaki üç noktaya bas ve Kaldır'ı seç.\n\nOyun kayıtların silinebilir, önemliyse önce yedekle.", $"{p.Store} aç")) return;
        var ok = false;
        try { ok = Games.OpenStore(p.Store!); } catch (Win32Exception) { }
        Status.Text = ok ? $"{p.Store} açıldı. Kütüphane'den {p.Name} yanındaki üç noktaya bas, Kaldır'ı seç." : $"{p.Store} bulunamadı. Mağazayı kurup oyunu oradan kaldır.";
        if (!ok) return;
        if (!_removing.Contains(p)) _removing.Add(p);
        _watch.Start();
    }

    async Task RemoveFolderAsync(ProgramEntry p)
    {
        var window = MainWindow.Of(this);
        if (p.Folder is not { } folder || !Games.LooksLikeGame(folder)) { Status.Text = $"{p.Name} klasörü değişmiş veya silinmiş."; return; }
        if (!await window.AskAsync($"{p.Name} klasörü silinsin mi?",
            $"Bu oyunun kaldırıcısı yok, bütün klasörü Geri Dönüşüm Kutusu'na taşınacak:\n\n{folder}\n\nİçinde oyun kayıtların veya kendi dosyaların varsa önce başka yere kopyala.", "Klasörü sil")) return;
        Status.Text = $"{p.Name} siliniyor…";
        Remove.IsEnabled = false;
        try { await Recycle.MoveAsync([folder], new WindowInteropHelper(window).Handle); } catch (Exception) { }
        Remove.IsEnabled = Removable;
        if (Directory.Exists(folder)) { Status.Text = $"{p.Name} silinemedi. Oyun açıksa kapatıp tekrar dene."; return; }
        window.BinChanged();
        await RemovedAsync(p);
    }

    async void WatchUninstaller(ProgramEntry p, System.Diagnostics.Process? run)
    {
        if (run is null || p.UninstallCommand.Contains("://")) { run?.Dispose(); return; }
        var time = System.Diagnostics.Stopwatch.StartNew();
        using (run)
            try { await run.WaitForExitAsync(); } catch (Exception x) when (x is InvalidOperationException or Win32Exception) { return; }
        if (time.Elapsed.TotalSeconds > 10) return;
        await Task.Delay(8000);
        if (_removing.Contains(p) && Programs.StillInstalled(p))
            Status.Text = $"{p.Name} kaldırıcısı hemen kapandı. Pencere görmüyorsan programın kendi kaldırıcısı bozuk; programı yeniden kurup sonra kaldır.";
    }

    async Task RemoveGhostAsync(ProgramEntry p)
    {
        if (!await MainWindow.Of(this).AskAsync($"{p.Name} listeden kaldırılsın mı?",
            "Programın dosyaları zaten silinmiş. Yalnızca Windows'taki eski kaydı silinecek, yer açılmaz. Kaydın yedeği saklanır.", "Listeden kaldır")) return;
        Remove.IsEnabled = false;
        var ok = false;
        try { ok = await Task.Run(() => GhostEntry.Remove(p)); }
        catch (Win32Exception x) when (x.NativeErrorCode == 1223) { Status.Text = "Yönetici izni verilmedi, kayıt silinmedi."; Remove.IsEnabled = Removable; return; }
        catch (Exception x) when (x is Win32Exception or IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        Remove.IsEnabled = Removable;
        if (ok) await RemovedAsync(p);
        else Status.Text = $"{p.Name} kaydı silinemedi.";
    }

    async void CheckRemoved()
    {
        foreach (var p in _removing.Where(p => !Programs.StillInstalled(p)).ToList())
        {
            _removing.Remove(p);
            await RemovedAsync(p);
        }
        if (_removing.Count == 0) _watch.Stop();
    }

    async Task RemovedAsync(ProgramEntry p)
    {
        _all.Remove(p);
        _all = [.. _all];
        Show();
        Status.Text = $"{p.Name} kaldırıldı.";
        var window = MainWindow.Of(this);
        window.ShowDisk();
        if (p.StorePackage is not null || window.Asking) return;

        var installed = _all;
        var (folders, size) = await Task.Run(() => { var f = Leftovers.Find(p, installed); return (f, Leftovers.Size(f)); });
        if (folders.Count == 0) return;
        if (!await window.AskAsync($"{p.Name} geride {Text.Size(size)} dosya bırakmış",
            "Bu klasörler Geri Dönüşüm Kutusu'na taşınsın mı? İçlerinde ayarlar veya oyun kayıtları olabilir.\n\n" + string.Join("\n", folders), "Kalıntıları sil")) return;
        try { await Recycle.MoveAsync(folders, new WindowInteropHelper(window).Handle); } catch (Exception) { }
        Status.Text = folders.Any(Directory.Exists) ? "Bazı kalıntılar kullanımda olduğu için silinemedi." : $"{p.Name} kalıntılarıyla birlikte kaldırıldı.";
        window.BinChanged();
    }
}
