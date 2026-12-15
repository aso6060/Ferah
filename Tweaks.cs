using Microsoft.Win32;

namespace Ferah;

public sealed record Tweak(string Name, string Info, (string Key, string Value, object On, object? Off)[] Values, string? About = null)
{
    const string Advanced = @"Software\Microsoft\Windows\CurrentVersion\Explorer\Advanced";
    const string Content = @"Software\Microsoft\Windows\CurrentVersion\ContentDeliveryManager";

    const string ClassicMenu = @"Software\Classes\CLSID\{86ca1aa0-34aa-4e8b-a509-50c905bae2a2}";

    public static readonly Tweak[] All =
    [
        new("Oyun Modu", "Oyun açıkken arka plan işleri kısılır", [(@"Software\Microsoft\GameBar", "AutoGameModeEnabled", 1, 0)]),
        new("Arka planda oyun kaydını kapat", "Xbox Game Bar sürekli kayıt yapmaz, oyunlar rahatlar",
        [
            (@"System\GameConfigStore", "GameDVR_Enabled", 0, 1),
            (@"Software\Microsoft\Windows\CurrentVersion\GameDVR", "AppCaptureEnabled", 0, 1)
        ], "Oyun klibi kaydediyorsan açma\nGame Bar'ın \"son anları kaydet\" özelliği çalışmaz. OBS gibi başka kayıt programları etkilenmez."),
        new("Saydamlık efektlerini kapat", "Ekran kartına ve pile binen yük azalır",
            [(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize", "EnableTransparency", 0, 1)]),
        new("Menüler beklemeden açılsın", "Oturumu kapatıp açınca etkinleşir", [(@"Control Panel\Desktop", "MenuShowDelay", "0", "400")]),
        new("Önerileri ve reklamları kapat", "Windows kendiliğinden uygulama önermez ve yüklemez",
        [
            (Content, "SilentInstalledAppsEnabled", 0, 1), (Content, "SystemPaneSuggestionsEnabled", 0, 1), (Content, "SoftLandingEnabled", 0, 1),
            (Content, "SubscribedContent-338388Enabled", 0, 1), (Content, "SubscribedContent-338389Enabled", 0, 1),
            (@"Software\Microsoft\Windows\CurrentVersion\AdvertisingInfo", "Enabled", 0, 1)
        ]),
        new("Kilit ekranı ipuçlarını kapat", "Kilit ekranında reklam ve öneri görünmez",
            [(Content, "RotatingLockScreenOverlayEnabled", 0, 1), (Content, "SubscribedContent-338387Enabled", 0, 1)]),
        new("Kişisel kullanım verisi paylaşma", "Yazma verisi ve kişiselleştirilmiş öneriler kapanır, Windows görüş sormaz",
        [
            (@"Software\Microsoft\Windows\CurrentVersion\Privacy", "TailoredExperiencesWithDiagnosticDataEnabled", 0, 1),
            (@"Software\Microsoft\Input\TIPC", "Enabled", 0, 1),
            (@"Software\Microsoft\Siuf\Rules", "NumberOfSIUFInPeriod", 0, null)
        ]),
        new("Başlat aramasında web sonuçlarını kapat", "Yalnızca bilgisayarındakiler aranır",
            [(@"Software\Microsoft\Windows\CurrentVersion\Search", "BingSearchEnabled", 0, 1)]),
        new("Fare hızlanmasını kapat", "Oyunlarda nişan daha tutarlı olur, oturumu kapatıp açınca etkinleşir",
            [(@"Control Panel\Mouse", "MouseSpeed", "0", "1"), (@"Control Panel\Mouse", "MouseThreshold1", "0", "6"), (@"Control Panel\Mouse", "MouseThreshold2", "0", "10")],
            "Alışmak birkaç gün sürebilir\nFareyi hızlı çekince imleç fazladan gitmez. İmleç ilk başta yavaş gelebilir. Bilgisayarı hızlandırmaz, yalnızca nişanı etkiler."),
        new("Görev çubuğuna \"Görevi sonlandır\" ekle", "Donan programı sağ tıkla kapatırsın", [(Advanced + @"\TaskbarDeveloperSettings", "TaskbarEndTask", 1, 0)]),
        new("Dosya uzantılarını göster", "resim.jpg.exe gibi sahte dosyaları fark edersin", [(Advanced, "HideFileExt", 0, 1)]),
        new("Eski sağ tık menüsü", "\"Diğer seçenekleri göster\" gerekmez, oturumu kapatıp açınca etkinleşir", [(ClassicMenu + @"\InprocServer32", "", "", null)],
            "Yalnızca Windows 11'de etkisi var\nOturumu kapatıp açınca görünür. Açık işlerini önce kaydet.")
    ];

    public bool IsOn(RegistryKey? root = null) => Values.All(v =>
    {
        using var key = (root ?? Registry.CurrentUser).OpenSubKey(v.Key);
        return Equals(key?.GetValue(v.Value) ?? (v.Value == "AutoGameModeEnabled" ? 1 : v.Off), v.On);
    });

    public void Set(bool on, RegistryKey? root = null)
    {
        foreach (var v in Values)
        {
            root ??= Registry.CurrentUser;
            if ((on ? v.On : v.Off) is { } value)
            {
                using var key = root.CreateSubKey(v.Key);
                key.SetValue(v.Value, value, value is int ? RegistryValueKind.DWord : RegistryValueKind.String);
            }
            else if (v.Key.StartsWith(ClassicMenu)) root.DeleteSubKeyTree(ClassicMenu, throwOnMissingSubKey: false);
            else
            {
                using var key = root.OpenSubKey(v.Key, writable: true);
                key?.DeleteValue(v.Value, throwOnMissingValue: false);
            }
        }
    }
}
