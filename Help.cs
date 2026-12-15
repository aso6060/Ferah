using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;

namespace Ferah;

public sealed class Help : Button
{
    public static readonly DependencyProperty TextProperty =
        DependencyProperty.Register(nameof(Text), typeof(string), typeof(Help), new(null, (d, _) => ((Help)d).Show()));
    public string? Text { get => (string?)GetValue(TextProperty); set => SetValue(TextProperty, value); }

    public static readonly DependencyProperty AboutProperty = DependencyProperty.RegisterAttached("About", typeof(string), typeof(Help));
    public static string? GetAbout(DependencyObject o) => (string?)o.GetValue(AboutProperty);
    public static void SetAbout(DependencyObject o, string? value) => o.SetValue(AboutProperty, value);

    readonly TextBlock _body = new() { TextWrapping = TextWrapping.Wrap, FontSize = 13.5, LineHeight = 20 };
    readonly ToolTip _tip;

    public Help()
    {
        _tip = new() { Content = _body, PlacementTarget = this, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom, VerticalOffset = 6 };
        _tip.SetResourceReference(StyleProperty, "HelpTip");
        ToolTip = _tip;
        ToolTipService.SetInitialShowDelay(this, 150);
        ToolTipService.SetShowDuration(this, int.MaxValue);
        ToolTipService.SetShowOnDisabled(this, true);
        MouseLeave += (_, _) => _tip.IsOpen = false;
        LostKeyboardFocus += (_, _) => _tip.IsOpen = false;
        Unloaded += (_, _) => _tip.IsOpen = false;
        Show();
    }

    protected override void OnClick() => _tip.IsOpen = true;

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape && _tip.IsOpen) { _tip.IsOpen = false; e.Handled = true; }
        base.OnPreviewKeyDown(e);
    }

    void Show()
    {
        Visibility = string.IsNullOrEmpty(Text) ? Visibility.Collapsed : Visibility.Visible;
        AutomationProperties.SetName(this, "Açıklama");
        AutomationProperties.SetHelpText(this, Text ?? "");
        _body.Inlines.Clear();
        var parts = (Text ?? "").Split('\n', 2);
        var head = new Run(parts[0]) { FontWeight = FontWeights.SemiBold };
        head.SetResourceReference(TextElement.ForegroundProperty, "Accent");
        _body.Inlines.Add(head);
        if (parts.Length == 2) _body.Inlines.Add(new Run("\n" + parts[1]));
    }
}
