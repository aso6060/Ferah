using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Windows;
using System.Windows.Controls;

namespace Ferah;

public partial class UpdatesView : UserControl, IPage
{
    NvidiaDriver? _driver;
    CancellationTokenSource? _download;
    readonly Dictionary<CheckBox, PendingUpdate> _updates = [];
    bool _opened, _busy;

    public UpdatesView() => InitializeComponent();

    public async void Opened()
    {
        if (_opened) return;
        _opened = true;
        await CheckAsync();
    }

    async void AgainClick(object sender, RoutedEventArgs e) => await CheckAsync();

    async Task CheckAsync()
    {
        Again.IsEnabled = false;
        await Task.WhenAll(CheckGpuAsync(), CheckWindowsAsync(), CheckAppsAsync());
        Again.IsEnabled = !_busy;
    }

    void Busy(bool busy)
    {
        _busy = busy;
        Again.IsEnabled = !busy;
    }

    async Task CheckGpuAsync()
    {
        _driver = null;
        GpuGo.Visibility = Visibility.Collapsed;
        GpuInfo.Text = "NVIDIA'ya soruluyor…";
        try
        {
            if (await Task.Run(Nvidia.FindGpu) is not { } gpu)
            {
                GpuName.Text = "NVIDIA kartı bulunamadı";
                GpuInfo.Text = "Bu bölüm yalnızca NVIDIA ekran kartlarıyla çalışır.";
                return;
            }
            GpuName.Text = gpu.Name;
            var latest = await Nvidia.FindLatestAsync(gpu.Name);
            var installed = Nvidia.Show(gpu.Installed);
            if (latest is null) GpuInfo.Text = $"Kurulu sürüm {installed}. Bu kart için NVIDIA'da kesin bir eşleşme bulunamadı.";
            else if (latest.Version <= gpu.Installed) GpuInfo.Text = $"Güncel. Kurulu sürüm {installed}.";
            else
            {
                _driver = latest;
                GpuInfo.Text = $"Yeni sürücü var: {Nvidia.Show(latest.Version)} ({latest.SizeText}, {latest.Released:d MMMM yyyy}). Kurulu sürüm {installed}.";
                GpuGo.Content = "Sürücüyü güncelle";
                GpuGo.Visibility = Visibility.Visible;
            }
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException) { GpuInfo.Text = "NVIDIA'ya ulaşılamadı. İnternetini kontrol edip yeniden denetle."; }
        catch (Exception) { GpuInfo.Text = "NVIDIA'nın yanıtı okunamadı. Daha sonra yeniden denetle."; }
    }

    async void GpuClick(object sender, RoutedEventArgs e)
    {
        if (_download is not null) { _download.Cancel(); return; }
        if (_driver is not { } driver) return;
        if (!await MainWindow.Of(this).AskAsync($"NVIDIA sürücüsü {Nvidia.Show(driver.Version)} indirilsin mi?",
            $"{driver.SizeText} doğrudan NVIDIA'dan indirilecek, imzası doğrulanınca NVIDIA'nın kurulum penceresi açılacak. NVIDIA App istemiyorsan orada yalnızca grafik sürücüsü seçeneğini işaretle. Kurulumda ekran birkaç saniye kararabilir; önce işini kaydet.",
            "İndir ve kur")) return;

        var path = Path.Combine(Path.GetTempPath(), "Ferah", $"nvidia-{Nvidia.Show(driver.Version)}.exe");
        _download = new();
        Busy(true);
        GpuGo.Content = "Vazgeç";
        GpuBar.Value = 0;
        GpuBar.Visibility = Visibility.Visible;
        string? message = null;
        try
        {
            long shown = 0;
            await Nvidia.DownloadAsync(driver.Url, path, (done, total) =>
            {
                if (done - shown < 8 << 20 && done != total) return;
                shown = done;
                Dispatcher.BeginInvoke(() =>
                {
                    if (_download is null) return;
                    GpuBar.Value = total > 0 ? (double)done / total : 0;
                    GpuInfo.Text = $"İndiriliyor: {Text.Size(done)} / {Text.Size(total)}";
                });
            }, _download.Token);
            _download.Token.ThrowIfCancellationRequested();
            GpuGo.IsEnabled = false;
            GpuInfo.Text = "İmza doğrulanıyor…";

            Process? setup;
            using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read))
            {
                if (!await Task.Run(() => Nvidia.IsSignedByNvidia(path))) throw new InvalidDataException("İmza NVIDIA'ya ait değil. Dosya silindi, kurulum yapılmadı.");
                setup = Process.Start(new ProcessStartInfo(path) { UseShellExecute = true });
            }
            GpuBar.Visibility = Visibility.Collapsed;
            GpuInfo.Text = "NVIDIA kurulum penceresi açıldı. Adımları orada tamamla.";
            if (setup is not null) using (setup) await setup.WaitForExitAsync();
        }
        catch (OperationCanceledException) { message = "İndirme iptal edildi."; }
        catch (Win32Exception x) when (x.NativeErrorCode == 1223) { message = "Yönetici izni verilmedi, kurulum yapılmadı."; }
        catch (Exception x) when (x is InvalidDataException or IOException) { message = x.Message; }
        catch (Exception) { message = "İndirme tamamlanamadı. İnternetini kontrol edip tekrar dene."; }
        finally
        {
            _download = null;
            try { File.Delete(path); } catch (Exception x) when (x is IOException or UnauthorizedAccessException) { }
            GpuBar.Visibility = Visibility.Collapsed;
            GpuGo.IsEnabled = true;
            Busy(false);
        }
        if (message is null) { await CheckGpuAsync(); return; }
        GpuInfo.Text = message;
        GpuGo.Content = "Sürücüyü güncelle";
    }

    readonly Dictionary<CheckBox, ProgramUpdate> _apps = [];

    async Task CheckAppsAsync()
    {
        _apps.Clear();
        AppRows.Children.Clear();
        AppGo.Visibility = Visibility.Collapsed;
        AppBar.Visibility = Visibility.Visible;
        AppInfo.Text = "Program güncellemeleri aranıyor…";
        try
        {
            var list = await Winget.SearchAsync();
            foreach (var u in list)
            {
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = u.Name, FontSize = 14, TextTrimming = TextTrimming.CharacterEllipsis });
                text.Children.Add(new TextBlock { Text = $"{u.Installed}  →  {u.Available}", Style = (Style)FindResource("Sub"), FontSize = 12.5 });
                var box = new CheckBox { Style = (Style)FindResource("Tick"), Content = text };
                System.Windows.Automation.AutomationProperties.SetName(box, u.Name);
                box.Click += (_, _) => AppGo.IsEnabled = _apps.Keys.Any(b => b.IsChecked == true);
                _apps[box] = u;
                AppRows.Children.Add(box);
            }
            AppInfo.Text = list.Count == 0 ? "Programların güncel." : $"{list.Count} programın yeni sürümü var. Güncellemek istediklerini seç.";
            AppGo.Visibility = list.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
            AppGo.IsEnabled = false;
        }
        catch (Exception) { AppInfo.Text = "Program güncellemeleri alınamadı. Windows'un winget aracı kurulu olmayabilir."; }
        AppBar.Visibility = Visibility.Collapsed;
    }

    async void AppClick(object sender, RoutedEventArgs e)
    {
        var chosen = _apps.Where(p => p.Key.IsChecked == true).Select(p => p.Value).ToArray();
        if (chosen.Length == 0 || !await MainWindow.Of(this).AskAsync($"{chosen.Length} program güncellensin mi?",
            "Programlar winget ile indirilip sırayla kurulacak. Açık olanları önce kapat. Devam edersen bu programların lisans koşullarını kabul etmiş olursun; Windows yönetici izni isteyebilir.",
            "Güncelle")) return;
        Busy(true);
        AppGo.IsEnabled = AppRows.IsEnabled = false;
        AppBar.Visibility = Visibility.Visible;
        var failed = new List<string>();
        for (var i = 0; i < chosen.Length; i++)
        {
            AppInfo.Text = $"{i + 1}/{chosen.Length} · {chosen[i].Name} güncelleniyor…";
            try { if (!await Winget.UpgradeAsync(chosen[i].Id)) failed.Add(chosen[i].Name); }
            catch (Exception) { failed.Add(chosen[i].Name); }
        }
        await CheckAppsAsync();
        AppRows.IsEnabled = true;
        AppInfo.Text = failed.Count == 0 ? $"{chosen.Length} program güncellendi." : $"Güncellenemedi: {string.Join(", ", failed)}";
        Busy(false);
    }

    async Task CheckWindowsAsync()
    {
        _updates.Clear();
        WinRows.Children.Clear();
        WinGo.Visibility = Visibility.Collapsed;
        WinBar.Visibility = Visibility.Visible;
        WinInfo.Text = "Güncellemeler aranıyor…";
        try
        {
            var list = await Task.Run(WinUpdate.Search);
            foreach (var u in list)
            {
                var text = new StackPanel();
                text.Children.Add(new TextBlock { Text = u.Title, FontSize = 14, TextWrapping = TextWrapping.Wrap });
                text.Children.Add(new TextBlock
                {
                    Text = u.Installable ? Text.Size(u.Bytes) : "Ek onay istiyor, Windows Ayarları'ndan kurulur",
                    Style = (Style)FindResource("Sub"), FontSize = 12.5
                });
                var box = new CheckBox { Style = (Style)FindResource("Tick"), Content = text, IsChecked = u.Installable, IsEnabled = u.Installable };
                System.Windows.Automation.AutomationProperties.SetName(box, u.Title);
                box.Click += (_, _) => ShowWinButton();
                _updates[box] = u;
                WinRows.Children.Add(box);
            }
            WinInfo.Text = list.Count == 0 ? "Windows güncel." : $"{list.Count} güncelleme bekliyor.";
            ShowWinButton();
        }
        catch (Exception) { WinInfo.Text = "Windows Update'e ulaşılamadı. Biraz sonra yeniden denetle."; }
        WinBar.Visibility = Visibility.Collapsed;
    }

    void ShowWinButton()
    {
        WinGo.Visibility = _updates.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        var any = _updates.Values.Any(u => u.Installable);
        WinGo.Content = any ? "Seçilenleri kur" : "Windows Ayarları'nı aç";
        WinGo.IsEnabled = !any || _updates.Keys.Any(b => b.IsChecked == true);
    }

    async void WinClick(object sender, RoutedEventArgs e)
    {
        var ids = _updates.Where(p => p.Key.IsChecked == true).Select(p => p.Value.Id).ToArray();
        if (ids.Length == 0)
        {
            Process.Start(new ProcessStartInfo("ms-settings:windowsupdate") { UseShellExecute = true })?.Dispose();
            return;
        }
        Busy(true);
        WinGo.IsEnabled = WinRows.IsEnabled = false;
        WinBar.Visibility = Visibility.Visible;
        WinInfo.Text = "Güncellemeler kuruluyor. Bilgisayarı kapatma, bu uzun sürebilir.";
        string message;
        try
        {
            message = await WinUpdate.InstallAsync(ids) switch
            {
                InstallResult.Ok => "Güncellemeler kuruldu.",
                InstallResult.Restart => "Güncellemeler kuruldu. Tamamlanması için bilgisayarı yeniden başlat.",
                InstallResult.Partial => "Güncellemelerin bir kısmı kurulamadı.",
                _ => "Güncellemeler kurulamadı. Windows Ayarları'ndan dene."
            };
            await CheckWindowsAsync();
        }
        catch (Win32Exception) { message = "Yönetici izni verilmedi, hiçbir şey kurulmadı."; }
        WinBar.Visibility = Visibility.Collapsed;
        WinRows.IsEnabled = true;
        ShowWinButton();
        WinInfo.Text = message;
        Busy(false);
    }
}
