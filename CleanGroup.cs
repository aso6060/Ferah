using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows;

namespace Ferah;

public sealed class CleanRow(string name, List<CleanItem> items) : INotifyPropertyChanged
{
    public string Name => name;
    public List<CleanItem> Items => items;
    public long Bytes { get; } = items.Sum(i => i.Bytes);
    public Verdict? Warn => items[0].Warn;
    public string SizeText => Bytes > 0 ? Text.Size(Bytes) : "?";
    public string Detail { get; } = items[0].Note ?? $"{items.Sum(i => i.Files):N0} {(items[0].Category == Category.Bin ? "öğe" : "dosya")}";
    public string Places { get; } = string.Join("\n", items.Select(i => i.Path).Distinct().Take(8)) + (items.Count > 8 ? "\n…" : "");

    public bool Selected
    {
        get => items.Any(i => i.Selected);
        set { foreach (var i in items) i.Selected = value; Refresh(); Changed?.Invoke(); }
    }
    public Action? Changed;
    public event PropertyChangedEventHandler? PropertyChanged;
    public void Refresh() => PropertyChanged?.Invoke(this, new(nameof(Selected)));
}

public sealed class CleanGroup(Category id, string name, string info, string about, string? section = null) : INotifyPropertyChanged
{
    public Category Id => id;
    public string Name => name;
    public string About => about;
    public string? Section => section;
    public Visibility SectionShown => section is null ? Visibility.Collapsed : Visibility.Visible;

    List<CleanRow> _rows = [];
    string[] _open = [];
    bool _loading = true, _expanded = !Closed().Contains(id.ToString()), _full;

    const int Few = 3;
    public bool HasDetail => _rows.Count > 1 || _rows.Any(r => r.Warn is not null);
    bool Long => _rows.Count > Few + 1;
    public string More => _full ? "Daha az göster" : $"{_rows.Count - Few} tane daha göster";
    public Visibility MoreShown => _expanded && Long ? Visibility.Visible : Visibility.Collapsed;
    public void ToggleFull() { _full = !_full; RaiseShown(); }
    void RaiseShown() { Raise(nameof(Shown)); Raise(nameof(More)); Raise(nameof(MoreShown)); }

    const string Settings = @"HKEY_CURRENT_USER\Software\Ferah", ClosedName = "KapaliGruplar";
    static string[] Closed() => (Microsoft.Win32.Registry.GetValue(Settings, ClosedName, null) as string ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries);
    static void Remember(string id, bool closed)
    {
        var others = Closed().Where(c => c != id);
        try { Microsoft.Win32.Registry.SetValue(Settings, ClosedName, string.Join(',', closed ? others.Append(id) : others)); }
        catch (UnauthorizedAccessException) { }
    }

    public List<CleanRow> Rows => _rows;
    public List<CleanRow>? Shown => !_expanded || !HasDetail ? null : _full || !Long ? _rows : _rows[..Few];
    public bool Any => _rows.Count > 0;
    public string Info => _loading ? "Taranıyor…" : _open.Length > 0 ? (Any ? "Açık olduğu için atlanan: " : "Önce kapat: ") + string.Join(", ", _open) : Any ? info : "Temiz";
    public string SizeText => _rows.Sum(r => r.Bytes) is > 0 and var bytes ? Text.Size(bytes) : "";
    public string Arrow => _expanded ? "\uE70E" : "\uE70D";
    public string ArrowName => $"{name}: ayrıntıyı {(_expanded ? "kapat" : "aç")}";

    public bool Selected
    {
        get => _rows.Any(r => r.Selected);
        set
        {
            foreach (var r in _rows) foreach (var i in r.Items) i.Selected = value && r.Warn is null;
            Refresh();
            Changed?.Invoke();
        }
    }
    public bool Expanded { get => _expanded; set { _expanded = value; Remember(id.ToString(), !value); RaiseShown(); Raise(nameof(Arrow)); Raise(nameof(ArrowName)); } }
    public Action? Changed;

    public void Loading() { _loading = true; _open = []; Set([]); _loading = true; Raise(nameof(Info)); }

    public void Open(string[] apps) => _open = apps;

    public void Set(IEnumerable<CleanItem> items)
    {
        _loading = false;
        _rows = [.. items.GroupBy(Title).Select(g => new CleanRow(g.Key, [.. g])).OrderBy(r => r.Warn is null ? 0 : 1).ThenByDescending(r => r.Bytes)];
        foreach (var r in _rows) r.Changed = () => { Raise(nameof(Selected)); Changed?.Invoke(); };
        foreach (var n in new[] { nameof(Info), nameof(SizeText), nameof(Any), nameof(HasDetail), nameof(Selected) }) Raise(n);
        RaiseShown();
    }

    void Refresh() { foreach (var r in _rows) r.Refresh(); Raise(nameof(Selected)); }

    static string Title(CleanItem i)
    {
        var parts = i.Name.Split(" · ");
        return parts.Length > 2 && parts[0] is "Unity" or "Unreal" ? $"{parts[1]} ({parts[0]} projesi)" : parts[0];
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    void Raise([CallerMemberName] string? name = null) => PropertyChanged?.Invoke(this, new(name));
}
