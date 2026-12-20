using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using System.Windows.Media;
using TMan.Core;

namespace TMan.ViewModels;

public sealed class StartupItem : ObservableObject
{
    private bool _enabled, _running;
    private DateTime? _disabledAt;

    public StartupItem(StartupRaw raw)
    {
        Raw = raw;
        _enabled = raw.Enabled;
        _disabledAt = raw.DisabledAt;
    }

    public StartupRaw Raw { get; }
    public string Name => Raw.Name;
    public string Command => Raw.Command;
    public string? FilePath => Raw.FilePath;
    public string Location => Raw.Location;
    public string Scope => Raw.Scope;
    public string Publisher => Raw.Publisher ?? "";
    public string Description => Raw.Description ?? "";
    public string Version => Raw.Version ?? "";
    public ImageSource? Icon => Raw.Icon;
    public bool FileExists => Raw.FileExists;
    public string FileExistsText => Raw.FileExists ? "Так" : "Файл не знайдено";
    public bool IsMicrosoft => Raw.IsMicrosoft;
    public bool CanToggle => Raw.CanToggle;

    public string Source => Raw.Kind switch
    {
        StartupKind.Registry => "Реєстр (Run)",
        StartupKind.RunOnce => "Реєстр (RunOnce)",
        StartupKind.Policy => "Групова політика",
        StartupKind.Folder => "Папка автозапуску",
        StartupKind.Task => "Планувальник завдань",
        _ => ""
    };

    public bool Enabled
    {
        get => _enabled;
        set { if (Set(ref _enabled, value)) Raise(nameof(StatusText)); }
    }

    public DateTime? DisabledAt { get => _disabledAt; set { if (Set(ref _disabledAt, value)) Raise(nameof(StatusText)); } }

    public string StatusText => Enabled ? "Увімкнено" : DisabledAt is { } d ? $"Вимкнено ({d:dd.MM.yyyy})" : "Вимкнено";

    public bool Running { get => _running; set { if (Set(ref _running, value)) Raise(nameof(RunningText)); } }
    public string RunningText => Running ? "Так" : "";

    internal string SearchText => $"{Name}\n{Command}\n{Publisher}\n{Description}\n{Location}".ToLowerInvariant();
}

public sealed class StartupViewModel : ObservableObject
{
    private string _filter = "", _filterLower = "";
    private bool _showMicrosoft;
    private bool _loading;
    private StartupItem? _selected;
    private string _summary = "";

    public StartupViewModel()
    {
        View = new ListCollectionView(Items) { Filter = FilterItem };
        View.SortDescriptions.Add(new SortDescription(nameof(StartupItem.Name), ListSortDirection.Ascending));
    }

    public ObservableCollection<StartupItem> Items { get; } = [];
    public ListCollectionView View { get; }
    public StartupItem? Selected { get => _selected; set => Set(ref _selected, value); }
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public bool Loading { get => _loading; private set => Set(ref _loading, value); }
    public long ScanMs { get; private set; }
    public Func<HashSet<string>>? RunningPathsProvider { get; set; }

    /// <summary>Completes when the current (or a new) scan has finished.</summary>
    public async Task EnsureLoadedAsync()
    {
        if (!Loading && Items.Count == 0) await RefreshAsync();
        while (Loading) await Task.Delay(100);
    }

    public string Filter
    {
        get => _filter;
        set
        {
            if (!Set(ref _filter, value)) return;
            _filterLower = value.Trim().ToLowerInvariant();
            View.Refresh();
        }
    }

    public bool ShowMicrosoft
    {
        get => _showMicrosoft;
        set { if (Set(ref _showMicrosoft, value)) { View.Refresh(); UpdateSummary(); } }
    }

    private bool FilterItem(object o)
    {
        var s = (StartupItem)o;
        if (!_showMicrosoft && s.IsMicrosoft && s.Raw.Kind == StartupKind.Task) return false;
        return _filterLower.Length == 0 || s.SearchText.Contains(_filterLower);
    }

    public async Task RefreshAsync()
    {
        if (Loading) return;
        Loading = true;
        Summary = "Сканування…";
        try
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            List<StartupRaw> raw;
            try { raw = await Task.Run(StartupScanner.Scan); }
            catch (Exception ex)
            {
                Summary = "Помилка сканування: " + ex.Message;
                return;
            }
            ScanMs = sw.ElapsedMilliseconds;
            string? selectedKey = Selected == null ? null : Key(Selected.Raw);
            Items.Clear();
            foreach (var r in raw) Items.Add(new StartupItem(r));
            if (selectedKey != null) Selected = Items.FirstOrDefault(i => Key(i.Raw) == selectedKey);
            if (RunningPathsProvider != null) UpdateRunning(RunningPathsProvider());
            UpdateSummary();
        }
        finally { Loading = false; }
    }

    private static string Key(StartupRaw r) => r.Location + "|" + r.Name;

    public void UpdateRunning(HashSet<string> runningPaths)
    {
        foreach (var i in Items)
            i.Running = i.FilePath != null && runningPaths.Contains(i.FilePath);
    }

    private void UpdateSummary()
    {
        int total = Items.Count(i => _showMicrosoft || !(i.IsMicrosoft && i.Raw.Kind == StartupKind.Task));
        int enabled = Items.Count(i => i.Enabled && (_showMicrosoft || !(i.IsMicrosoft && i.Raw.Kind == StartupKind.Task)));
        Summary = $"Записів: {total}  ·  увімкнено: {enabled}  ·  вимкнено: {total - enabled}";
    }

    public string? Toggle(StartupItem item, bool enable)
    {
        var err = StartupScanner.SetEnabled(item.Raw, enable);
        if (err == null)
        {
            item.Enabled = enable;
            item.DisabledAt = enable ? null : DateTime.Now;
            UpdateSummary();
        }
        return err;
    }

    public string? Delete(StartupItem item)
    {
        var err = StartupScanner.Delete(item.Raw);
        if (err == null)
        {
            Items.Remove(item);
            UpdateSummary();
        }
        return err;
    }
}
