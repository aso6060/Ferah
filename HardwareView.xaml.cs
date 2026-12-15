using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;

namespace Ferah;

public partial class HardwareView : UserControl, IPage
{
    const string Ready = "Bilgisayarındaki parçalar. Kopyalayıp arkadaşına gönderebilirsin.";
    List<Part> _parts = [];
    bool _opened;

    public HardwareView() => InitializeComponent();

    public async void Opened()
    {
        if (_opened) return;
        _opened = true;
        Info.Text = "Parçalar okunuyor…";
        try { _parts = await App.RunQuietly(Hardware.Read); } catch (Exception) { }
        if (_parts.Count == 0)
        {
            Info.Text = "Windows donanım bilgisini vermedi. Sekmeye yeniden girip tekrar dene.";
            _opened = false;
            return;
        }
        List<Part> left = [], right = [];
        int a = 0, b = 0;
        foreach (var part in _parts)
        {
            var height = 4 + part.Facts.Count + (part.Note is null ? 0 : 2);
            if (a <= b) { left.Add(part); a += height; } else { right.Add(part); b += height; }
        }
        Left.ItemsSource = left;
        Right.ItemsSource = right;
        Info.Text = Ready;
        Copy.IsEnabled = true;
    }

    async void CopyClick(object sender, RoutedEventArgs e)
    {
        var text = string.Join("\r\n\r\n", _parts.Select(p => $"{p.Title}: {p.Model}\r\n" + string.Join("\r\n", p.Facts.Select(f => $"  {f.Name}: {f.Value}"))));
        try { Clipboard.SetText(text); Info.Text = "Kopyalandı. İstediğin yere yapıştırabilirsin."; }
        catch (ExternalException) { Info.Text = "Başka bir program panoyu kullanıyor, tekrar dene."; }
        await Task.Delay(4000);
        Info.Text = Ready;
    }
}
