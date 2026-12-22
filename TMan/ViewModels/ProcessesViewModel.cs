using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using TMan.Core;

namespace TMan.ViewModels;

public sealed class ProcessesViewModel : ObservableObject
{
    private readonly Dictionary<ProcKey, ProcessItem> _map = new();
    private string _filter = "";
    private string _filterLower = "";
    private bool _treeMode;
    private ProcessItem? _selected;
    private SortDescription _flatSort = new(nameof(ProcessItem.Cpu), ListSortDirection.Descending);
    private string _summary = "";

    public ProcessesViewModel()
    {
        View = new ListCollectionView(Items) { IsLiveSorting = true, Filter = FilterItem };
        ApplySort(_flatSort);
    }

    public ObservableCollection<ProcessItem> Items { get; } = [];
    public ListCollectionView View { get; }
    public HashSet<string> RunningPaths { get; private set; } = new(StringComparer.OrdinalIgnoreCase);

    public string Summary { get => _summary; private set => Set(ref _summary, value); }

    public ProcessItem? Selected
    {
        get => _selected;
        set => Set(ref _selected, value);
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

    public bool TreeMode
    {
        get => _treeMode;
        set
        {
            if (!Set(ref _treeMode, value)) return;
            if (value)
            {
                ComputeTree();
                ApplySort(new SortDescription(nameof(ProcessItem.TreeOrder), ListSortDirection.Ascending));
            }
            else
            {
                foreach (var i in Items) i.Depth = 0;
                ApplySort(_flatSort);
            }
        }
    }

    /// <summary>Called by the grid when the user clicks a column header.</summary>
    public void SortBy(string property, ListSortDirection dir)
    {
        _flatSort = new SortDescription(property, dir);
        if (_treeMode) TreeMode = false; // header click leaves tree mode
        else ApplySort(_flatSort);
    }

    public SortDescription CurrentSort => _treeMode ? new SortDescription(nameof(ProcessItem.TreeOrder), ListSortDirection.Ascending) : _flatSort;

    private void ApplySort(SortDescription sd)
    {
        using (View.DeferRefresh())
        {
            View.SortDescriptions.Clear();
            View.LiveSortingProperties.Clear();
            View.SortDescriptions.Add(sd);
            View.LiveSortingProperties.Add(sd.PropertyName);
            if (sd.PropertyName != nameof(ProcessItem.TreeOrder))
            {
                string tie = sd.PropertyName == nameof(ProcessItem.Name) ? nameof(ProcessItem.Pid) : nameof(ProcessItem.Name);
                View.SortDescriptions.Add(new SortDescription(tie, ListSortDirection.Ascending));
            }
        }
    }

    private bool FilterItem(object o)
    {
        if (_filterLower.Length == 0) return true;
        var p = (ProcessItem)o;
        return p.SearchText.Contains(_filterLower)
               || p.WindowTitle.Contains(_filterLower, StringComparison.OrdinalIgnoreCase)
               || p.Services.Contains(_filterLower, StringComparison.OrdinalIgnoreCase);
    }

    public void Apply(ProcessSnapshot snap, IReadOnlyDictionary<int, string> servicesByPid)
    {
        var seen = new HashSet<ProcKey>(snap.Items.Count);
        bool added = false;
        foreach (var s in snap.Items)
        {
            if (!_map.TryGetValue(s.Key, out var item))
            {
                item = new ProcessItem(s);
                _map.Add(s.Key, item);
                Items.Add(item);
                added = true;
            }
            item.Update(s);
            seen.Add(s.Key);
        }
        bool removed = false;
        for (int i = Items.Count - 1; i >= 0; i--)
        {
            if (seen.Contains(Items[i].Key)) continue;
            _map.Remove(Items[i].Key);
            Items.RemoveAt(i);
            removed = true;
        }

        var byPid = new Dictionary<int, ProcessItem>(Items.Count);
        foreach (var it in Items) byPid[it.Pid] = it;
        var paths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var it in Items)
        {
            if (it.Path != null) paths.Add(it.Path);
            it.Services = servicesByPid.TryGetValue(it.Pid, out var svc) ? svc : "";
            if (it.ParentPid == 0 || it.Pid == 4)
                it.ParentName = "—";
            else if (byPid.TryGetValue(it.ParentPid, out var parent) && parent.StartTime <= it.StartTime)
                it.ParentName = $"{parent.Name} ({parent.Pid})";
            else
                it.ParentName = $"<завершено> ({it.ParentPid})";
        }
        RunningPaths = paths;
        if (_treeMode && (added || removed)) ComputeTree();

        Summary = $"Процесів: {Items.Count}  ·  показано: {View.Count}";
    }

    public void RefreshIcons()
    {
        foreach (var i in Items) i.RefreshIcon();
    }

    private void ComputeTree()
    {
        var byPid = new Dictionary<int, ProcessItem>(Items.Count);
        foreach (var it in Items) byPid[it.Pid] = it;
        var children = new Dictionary<int, List<ProcessItem>>();
        var roots = new List<ProcessItem>();
        foreach (var it in Items)
        {
            if (it.Pid != it.ParentPid && it.Pid != 4 && byPid.TryGetValue(it.ParentPid, out var parent) && parent.StartTime <= it.StartTime)
            {
                if (!children.TryGetValue(parent.Pid, out var list)) children[parent.Pid] = list = [];
                list.Add(it);
            }
            else roots.Add(it);
        }
        int order = 0;
        var stack = new Stack<(ProcessItem item, int depth)>();
        foreach (var r in roots.OrderByDescending(r => r.StartTime)) stack.Push((r, 0));
        var visited = new HashSet<int>();
        while (stack.Count > 0)
        {
            var (item, depth) = stack.Pop();
            if (!visited.Add(item.Pid)) continue;
            item.TreeOrder = order++;
            item.Depth = depth;
            if (children.TryGetValue(item.Pid, out var kids))
            {
                item.ChildCount = kids.Count;
                foreach (var k in kids.OrderByDescending(k => k.StartTime)) stack.Push((k, depth + 1));
            }
            else item.ChildCount = 0;
        }
    }

    public ProcessItem? FindByPid(int pid) => Items.FirstOrDefault(i => i.Pid == pid);

    /// <summary>All descendants of a process (for "end process tree").</summary>
    public List<ProcessItem> Descendants(ProcessItem root)
    {
        var result = new List<ProcessItem>();
        var queue = new Queue<ProcessItem>();
        queue.Enqueue(root);
        while (queue.Count > 0)
        {
            var cur = queue.Dequeue();
            foreach (var it in Items)
                if (it.ParentPid == cur.Pid && it.StartTime >= cur.StartTime && it != cur && !result.Contains(it))
                {
                    result.Add(it);
                    queue.Enqueue(it);
                }
        }
        return result;
    }
}
