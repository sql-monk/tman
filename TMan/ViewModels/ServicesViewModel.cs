using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Text.RegularExpressions;
using System.Windows.Data;
using TMan.Core;

namespace TMan.ViewModels;

public sealed partial class ServiceItem : ObservableObject
{
    private string _displayName = "", _description = "", _startType = "", _account = "", _binaryPath = "", _group = "", _dependencies = "", _dependents = "";
    private uint _state, _controls, _startTypeRaw;
    private int _pid;
    private bool _delayed;

    public ServiceItem(string name) => Name = name;

    public string Name { get; }
    public string DisplayName { get => _displayName; set => Set(ref _displayName, value); }
    public string Description { get => _description; set => Set(ref _description, value); }
    public string StartType { get => _startType; set => Set(ref _startType, value); }
    public uint StartTypeRaw { get => _startTypeRaw; set => Set(ref _startTypeRaw, value); }
    public bool Delayed { get => _delayed; set => Set(ref _delayed, value); }
    public string Account { get => _account; set => Set(ref _account, value); }
    public string BinaryPath { get => _binaryPath; set => Set(ref _binaryPath, value); }
    public string Group { get => _group; set => Set(ref _group, value); }
    public string Dependencies { get => _dependencies; set => Set(ref _dependencies, value); }
    public string Dependents { get => _dependents; set => Set(ref _dependents, value); }
    public uint Type { get; set; }
    public string TypeText => (Type & 0x40) != 0 ? "Користувацька" : (Type & 0x10) != 0 ? "Власний процес" : "Спільний процес";

    public int Pid { get => _pid; set { if (Set(ref _pid, value)) Raise(nameof(PidText)); } }
    public string PidText => Pid > 0 ? Pid.ToString() : "";

    public uint State
    {
        get => _state;
        set { if (Set(ref _state, value)) { Raise(nameof(StateText)); Raise(nameof(IsRunning)); } }
    }

    public uint ControlsAccepted { get => _controls; set => Set(ref _controls, value); }

    public void RaiseCaps()
    {
        Raise(nameof(CanStop));
        Raise(nameof(CanPause));
        Raise(nameof(CanContinue));
    }
    public bool IsRunning => State == 4;
    public bool CanStop => (ControlsAccepted & 1) != 0 && State == 4;
    public bool CanPause => (ControlsAccepted & 2) != 0 && State == 4;
    public bool CanContinue => (ControlsAccepted & 2) != 0 && State == 7;

    public string StateText => State switch
    {
        1 => "Зупинено",
        2 => "Запускається…",
        3 => "Зупиняється…",
        4 => "Працює",
        5 => "Продовжується…",
        6 => "Призупиняється…",
        7 => "Призупинено",
        _ => "?"
    };

    /// <summary>Path of the executable, extracted from the ImagePath command line.</summary>
    public string? ExecutablePath
    {
        get
        {
            var p = Environment.ExpandEnvironmentVariables(BinaryPath.Trim());
            if (p.StartsWith('"')) return p[1..].Split('"')[0];
            int exe = p.IndexOf(".exe", StringComparison.OrdinalIgnoreCase);
            return exe > 0 ? p[..(exe + 4)] : p.Split(' ')[0];
        }
    }

    internal string SearchText => $"{Name}\n{DisplayName}\n{Description}\n{Group}\n{BinaryPath}\n{Account}".ToLowerInvariant();

    [GeneratedRegex(@"\s-k\s+(\S+)", RegexOptions.IgnoreCase)]
    internal static partial Regex SvchostGroupRx();
}

public sealed class ServicesViewModel : ObservableObject
{
    private readonly Dictionary<string, ServiceItem> _map = new(StringComparer.OrdinalIgnoreCase);
    private string _filter = "", _filterLower = "";
    private int _stateFilter; // 0 all, 1 running, 2 stopped
    private ServiceItem? _selected;
    private string _summary = "";
    private bool _refreshing;

    public ServicesViewModel()
    {
        View = new ListCollectionView(Items) { Filter = FilterItem, IsLiveFiltering = true };
        View.LiveFilteringProperties.Add(nameof(ServiceItem.State));
        View.SortDescriptions.Add(new SortDescription(nameof(ServiceItem.Name), ListSortDirection.Ascending));
    }

    public ObservableCollection<ServiceItem> Items { get; } = [];
    public ListCollectionView View { get; }
    public IReadOnlyDictionary<int, string> ByPid { get; private set; } = new Dictionary<int, string>();
    public string Summary { get => _summary; private set => Set(ref _summary, value); }
    public ServiceItem? Selected { get => _selected; set => Set(ref _selected, value); }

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

    public int StateFilter
    {
        get => _stateFilter;
        set { if (Set(ref _stateFilter, value)) View.Refresh(); }
    }

    private bool FilterItem(object o)
    {
        var s = (ServiceItem)o;
        if (_stateFilter == 1 && s.State != 4) return false;
        if (_stateFilter == 2 && s.State != 1) return false;
        if (_filterLower.Length == 0) return true;
        if (int.TryParse(_filterLower, out int pid) && s.Pid == pid) return true;
        return s.SearchText.Contains(_filterLower);
    }

    /// <summary>
    /// Refreshes status (cheap). Loads configuration for new services. The first call at startup passes in what
    /// <see cref="WarmStart"/> has already read.
    /// </summary>
    public async Task RefreshAsync(bool reloadConfig = false, List<ServiceStatusRaw>? status = null,
        Dictionary<string, ServiceConfigRaw>? configs = null)
    {
        if (_refreshing) return;
        _refreshing = true;
        try
        {
            var raw = status ?? await Task.Run(ServiceManager.EnumStatus);
            var newNames = new List<string>();
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var r in raw)
            {
                seen.Add(r.Name);
                if (!_map.TryGetValue(r.Name, out var item))
                {
                    item = new ServiceItem(r.Name);
                    _map[r.Name] = item;
                    Items.Add(item);
                    newNames.Add(r.Name);
                }
                item.DisplayName = r.DisplayName;
                item.Type = r.Type;
                item.State = r.State;
                item.ControlsAccepted = r.ControlsAccepted;
                item.Pid = r.State == 1 ? 0 : r.Pid;
                item.RaiseCaps();
            }
            for (int i = Items.Count - 1; i >= 0; i--)
                if (!seen.Contains(Items[i].Name))
                {
                    _map.Remove(Items[i].Name);
                    Items.RemoveAt(i);
                }

            var toLoad = reloadConfig ? Items.Select(i => i.Name).ToList() : newNames;
            if (toLoad.Count > 0)
            {
                var cfgs = configs ?? await Task.Run(() => ServiceManager.QueryConfigs(toLoad));
                foreach (var (name, cfg) in cfgs)
                    if (_map.TryGetValue(name, out var item)) ApplyConfig(item, cfg);
                ComputeDependents();
            }

            var byPid = new Dictionary<int, string>();
            foreach (var g in Items.Where(i => i.Pid > 0).GroupBy(i => i.Pid))
                byPid[g.Key] = string.Join(", ", g.Select(i => i.Name).OrderBy(n => n));
            ByPid = byPid;

            int running = Items.Count(i => i.State == 4);
            Summary = $"Служб: {Items.Count}  ·  працює: {running}  ·  зупинено: {Items.Count(i => i.State == 1)}";
        }
        finally { _refreshing = false; }
    }

    public async Task ReloadOneAsync(ServiceItem item)
    {
        var cfgs = await Task.Run(() => ServiceManager.QueryConfigs([item.Name]));
        if (cfgs.TryGetValue(item.Name, out var cfg)) ApplyConfig(item, cfg);
    }

    private static void ApplyConfig(ServiceItem item, ServiceConfigRaw cfg)
    {
        item.StartTypeRaw = cfg.StartType;
        item.Delayed = cfg.DelayedAuto;
        string st = cfg.StartType switch
        {
            0 => "Завантаження",
            1 => "Система",
            2 => cfg.DelayedAuto ? "Автоматично (відкладено)" : "Автоматично",
            3 => "Вручну",
            4 => "Вимкнено",
            _ => cfg.StartType.ToString()
        };
        if (cfg.TriggerCount > 0 && cfg.StartType is 2 or 3) st += " · тригер";
        item.StartType = st;
        item.Account = cfg.Account;
        item.BinaryPath = cfg.BinaryPath;
        item.Description = cfg.Description;
        var m = ServiceItem.SvchostGroupRx().Match(cfg.BinaryPath);
        item.Group = m.Success ? m.Groups[1].Value : cfg.LoadOrderGroup;
        item.Dependencies = string.Join(", ", cfg.Dependencies.Select(d => d.StartsWith('+') ? "група " + d[1..] : d));
    }

    private void ComputeDependents()
    {
        var dependents = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in Items)
            foreach (var dep in item.Dependencies.Split(", ", StringSplitOptions.RemoveEmptyEntries))
            {
                if (!dependents.TryGetValue(dep, out var list)) dependents[dep] = list = [];
                list.Add(item.Name);
            }
        foreach (var item in Items)
            item.Dependents = dependents.TryGetValue(item.Name, out var l) ? string.Join(", ", l.OrderBy(x => x)) : "";
    }
}
