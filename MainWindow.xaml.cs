// asobaba
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;

namespace Ferah;

interface IPage { void Opened(); }

public partial class MainWindow : Window
{
    public static bool Animate => SystemParameters.ClientAreaAnimation;

    TaskCompletionSource<bool>? _answer;
    public bool Asking => AskLayer.Visibility == Visibility.Visible;

    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) =>
        {
            var hwnd = new WindowInteropHelper(this).Handle;
            int dark = 1, color = 0x17150E;
            DwmSetWindowAttribute(hwnd, 20, ref dark, 4);
            DwmSetWindowAttribute(hwnd, 35, ref color, 4);
        };
        Loaded += (_, _) => { ShowDisk(); Show(NavButtons.Children.OfType<RadioButton>().First(b => b.IsChecked == true)); };
    }

    [DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static MainWindow Of(DependencyObject view) => (MainWindow)GetWindow(view);

    public async void ShowDisk()
    {
        var drives = await Task.Run(() =>
        {
            var list = new List<(string Name, long Free, long Total)>();
            foreach (var name in DiskScan.FixedDrives())
                try { var d = new DriveInfo(name); list.Add((name.TrimEnd('\\'), d.AvailableFreeSpace, d.TotalSize)); }
                catch (IOException) { }
            return list;
        });
        Disks.Children.Clear();
        foreach (var (name, free, total) in drives)
        {
            var space = Levels.Space(free, total);
            Disks.Children.Add(new TextBlock { Style = (Style)FindResource("Sub"), Text = $"{name} {Text.Size(free)} boş{(space == Level.Bad ? ", az kaldı" : "")}", Margin = new(0, 12, 0, 6) });
            var bar = new ProgressBar { Maximum = 1, Value = 1 - (double)free / total, Foreground = Levels.Of(space) };
            System.Windows.Automation.AutomationProperties.SetName(bar, $"{name} doluluğu");
            Disks.Children.Add(bar);
        }
    }

    public void BinChanged()
    {
        ShowDisk();
        Pages.Children.OfType<CleanView>().First().Invalidate();
    }

    void Navigate(object sender, RoutedEventArgs e)
    {
        if (IsLoaded) Show((RadioButton)sender);
    }

    void Show(RadioButton tab)
    {
        var index = NavButtons.Children.IndexOf(tab);
        for (var i = 0; i < Pages.Children.Count; i++)
            Pages.Children[i].Visibility = i == index ? Visibility.Visible : Visibility.Collapsed;
        var y = index * 46.0;
        if (Animate)
        {
            NavMark.BeginAnimation(TranslateTransform.YProperty, new DoubleAnimation(y, TimeSpan.FromMilliseconds(220)) { EasingFunction = new CubicEase() });
            Pages.Children[index].BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)));
        }
        else NavMark.Y = y;
        ((IPage)Pages.Children[index]).Opened();
    }

    public async Task<bool> AskAsync(string title, string body, string yes)
    {
        AskTitle.Text = title;
        AskBody.Text = body;
        AskYes.Content = yes;
        Shell.IsEnabled = false;
        AskLayer.Visibility = Visibility.Visible;
        AskNo.Focus();
        _answer = new();
        var result = await _answer.Task;
        AskLayer.Visibility = Visibility.Collapsed;
        Shell.IsEnabled = true;
        return result;
    }

    System.Windows.Threading.DispatcherTimer? _clock;

    public void WorkStart(string title, string text)
    {
        WorkTitle.Text = title;
        WorkSteps.Children.Clear();
        WorkText.Text = text;
        WorkText.Foreground = (Brush)FindResource("Ink");
        (WorkBar.Visibility, WorkBar.IsIndeterminate, WorkBar.Foreground) = (Visibility.Visible, true, (Brush)FindResource("Accent"));
        WorkClose.Content = "Arkada sürsün";
        _clock?.Stop();
        var start = DateTime.UtcNow;
        void Tick() => WorkTime.Text = DateTime.UtcNow - start is { TotalMinutes: >= 1 } t ? $"{(int)t.TotalMinutes} dk {t.Seconds} sn" : $"{(int)(DateTime.UtcNow - start).TotalSeconds} sn";
        _clock = new(TimeSpan.FromSeconds(1), System.Windows.Threading.DispatcherPriority.Normal, (_, _) => Tick(), Dispatcher);
        Tick();
        WorkShow(true);
    }

    public void WorkReport(CareStep s)
    {
        if (s.Step is not null) { WorkText.Text = s.Step; WorkBar.IsIndeterminate = true; }
        if (s.Percent is { } percent) { WorkBar.IsIndeterminate = false; WorkBar.Value = percent; }
        if (s.Finished is not null)
            WorkSteps.Children.Add(new TextBlock { Text = (s.Ok ? "✓  " : "✕  ") + s.Finished + (s.Ok ? "" : ": yapılamadı"), FontSize = 14, Margin = new(0, 3, 0, 0), Foreground = s.Ok ? Levels.Good : Levels.Bad });
    }

    public void WorkEnd(bool ok, string text)
    {
        _clock?.Stop();
        WorkText.Text = text;
        (WorkBar.IsIndeterminate, WorkBar.Value, WorkBar.Foreground) = (false, 100, ok ? Levels.Good : Levels.Bad);
        WorkClose.Content = "Tamam";
        if (!Asking) WorkShow(true);
    }

    public void WorkShow(bool show)
    {
        WorkLayer.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        Shell.IsEnabled = !show;
        if (show) WorkClose.Focus();
    }

    void WorkHide(object sender, RoutedEventArgs e) => WorkShow(false);

    void AskAnswer(object sender, RoutedEventArgs e) => _answer?.TrySetResult(sender == AskYes);
}
