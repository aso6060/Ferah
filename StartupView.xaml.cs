using System.IO;
using System.Windows;
using System.Windows.Controls;

namespace Ferah;

public partial class StartupView : UserControl, IPage
{
    public StartupView() => InitializeComponent();

    bool _caring;

    void AddPowerPlan()
    {
        const string info = "İşlemci hep hazır bekler. Dizüstünde ısı ve pil tüketimi artar, prizdeyken kullan";
        var box = new CheckBox { Style = (Style)FindResource("Switch"), Content = "Nihai performans güç planı", Tag = info, IsChecked = PowerPlan.IsOn() };
        Help.SetAbout(box, "Dizüstünde yalnızca prizdeyken kullan\nİşlemci boştayken de yavaşlamaz. Hız farkı genelde küçüktür; ısı, fan sesi ve pil tüketimi artar. Kapatınca önceki güç planına dönülür.");
        box.Click += async (_, _) =>
        {
            var on = box.IsChecked == true;
            box.IsEnabled = false;
            bool ok;
            try { ok = await Task.Run(() => PowerPlan.Set(on)); } catch (Exception) { ok = false; }
            box.IsChecked = PowerPlan.IsOn();
            box.Tag = ok ? info : "Windows bu bilgisayarda güç planını değiştirmeye izin vermedi";
            box.IsEnabled = true;
        };
        TweakRows.Children.Add(box);
    }

    void ShowCare()
    {
        CareRows.Children.Clear();
        foreach (var care in Maintenance.All())
        {
            var row = new DockPanel { Margin = new(0, 10, 0, 0) };
            var go = new Button { Style = (Style)FindResource("Quiet"), Content = care.Button, MinWidth = 96, VerticalAlignment = VerticalAlignment.Center };
            System.Windows.Automation.AutomationProperties.SetName(go, $"{care.Name}: {care.Button}");
            DockPanel.SetDock(go, Dock.Right);
            go.Click += async (_, _) => await CareAsync(care);
            var text = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            var title = new StackPanel { Orientation = Orientation.Horizontal };
            title.Children.Add(new TextBlock { Text = care.Name, FontSize = 14.5, VerticalAlignment = VerticalAlignment.Center });
            title.Children.Add(new Help { Text = care.About });
            text.Children.Add(title);
            text.Children.Add(new TextBlock { Text = care.Info, Style = (Style)FindResource("Sub"), FontSize = 12.5 });
            row.Children.Add(go);
            row.Children.Add(text);
            CareRows.Children.Add(row);
        }
    }

    async Task CareAsync(Maintenance care)
    {
        if (care.Admin && !await MainWindow.Of(this).AskAsync(care.Name, care.Question, care.Button)) return;
        var window = MainWindow.Of(this);
        _caring = true;
        CareRows.IsEnabled = false;
        CareInfo.Text = $"{care.Name}: çalışıyor…";
        if (!care.OpensWindow) window.WorkStart(care.Name, care.Admin ? "Windows izin sorarsa \"Evet\"e bas" : "Çalışıyor");
        var progress = new Progress<CareStep>(s => { if (_caring) window.WorkReport(s); });
        int? code;
        try { code = await care.RunAsync(progress); } catch (Exception) { code = 1; }
        if (code == RestorePoint.ProtectionOff && care.Id == "nokta")
        {
            window.WorkShow(false);
            if (await window.AskAsync("Sistem Koruması açılsın mı?",
                "Windows'un Sistem Koruması bu bilgisayarda kapalı görünüyor, bu yüzden nokta oluşturulamadı. Açılırsa Windows, C: diskinin bir kısmını geri yükleme noktaları için kullanır.".Replace("C:", Environment.GetEnvironmentVariable("SystemDrive")), "Aç ve oluştur"))
            {
                window.WorkStart(care.Name, "Windows izin sorarsa \"Evet\"e bas");
                try { code = await (care with { Id = "nokta-ac" }).RunAsync(progress); } catch (Exception) { code = 1; }
            }
        }
        _caring = false;
        if (!care.OpensWindow)
            window.WorkEnd(code == 0, code switch
            {
                0 => care.Result,
                null => "Başlamadı, çünkü Windows'un izin penceresinde \"Evet\" denmedi.",
                RestorePoint.ProtectionOff when care.Id == "nokta" => "Sistem Koruması kapalı olduğu için nokta oluşturulmadı.",
                _ => "Tamamlanamadı. Bilgisayarı yeniden başlatıp bir daha dene."
            });
        CareInfo.Text = $"{care.Name}: " + code switch { 0 => care.OpensWindow ? "Windows penceresi açıldı." : "tamamlandı.", null => "izin verilmedi.", _ => "tamamlanamadı." };
        CareRows.IsEnabled = true;
        ShowCare();
        MainWindow.Of(this).ShowDisk();
    }

    public void Opened()
    {
        TweakRows.Children.Clear();
        AddPowerPlan();
        foreach (var tweak in Tweak.All)
        {
            var box = new CheckBox { Style = (Style)FindResource("Switch"), Content = tweak.Name, Tag = tweak.Info, IsChecked = tweak.IsOn() };
            Help.SetAbout(box, tweak.About);
            box.Click += (_, _) =>
            {
                try { tweak.Set(box.IsChecked == true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    box.IsChecked = !box.IsChecked;
                    box.Tag = "Windows bu değişikliğe izin vermedi";
                }
            };
            TweakRows.Children.Add(box);
        }
        Rows.Children.Clear();
        if (!_caring) ShowCare();
        List<StartupEntry> entries;
        try { entries = Startup.List(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            Info.Text = "Liste okunamadı.";
            return;
        }
        Info.Text = entries.Count == 0
            ? "Hesabında Windows ile açılan program yok."
            : "Kullanmadıklarını kapat, bilgisayar daha hızlı açılsın. Programlar silinmez.";
        foreach (var entry in entries.OrderByDescending(e => e.Enabled))
        {
            var box = new CheckBox { Style = (Style)FindResource("Switch"), Content = entry.Name, IsChecked = entry.Enabled };
            box.Click += (_, _) =>
            {
                try { Startup.Set(entry.ApprovedKey, entry.Key, box.IsChecked == true); }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    box.IsChecked = !box.IsChecked;
                    box.Tag = "Windows bu değişikliğe izin vermedi";
                }
            };
            Rows.Children.Add(box);
        }
    }
}
