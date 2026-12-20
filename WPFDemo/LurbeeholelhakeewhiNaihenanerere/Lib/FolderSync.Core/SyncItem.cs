using System.ComponentModel;

namespace FolderSync.Core;

public enum Change { Equal, Create, Replace, Delete, Conflict, Skipped, Mixed }

public sealed record Stamp(bool Folder, long Length, DateTime Modified, DateTime Created, bool Link)
{
    internal static Stamp Read(FileSystemInfo entry) => new(entry is DirectoryInfo,
        entry is FileInfo file ? file.Length : 0, entry.LastWriteTimeUtc, entry.CreationTimeUtc,
        entry.Attributes.HasFlag(FileAttributes.ReparsePoint));
}

public sealed class SyncItem : INotifyPropertyChanged
{
    internal SyncItem? Parent { get; private set; }
    private bool? selected;
    private int checkedCount, partialCount, selectableCount;

    internal SyncItem(string path, Stamp? left, Stamp? right, Change change, List<SyncItem> children)
    {
        Path = path;
        Left = left;
        Right = right;
        VisibleChildren = Children = children.AsReadOnly();
        foreach (var child in children) child.Parent = this;
        Protected = change is Change.Conflict or Change.Skipped || children.Any(c => c.Protected);
        Action = change switch
        {
            Change.Delete when Protected => Change.Skipped,
            Change.Equal when children.Any(c => c.Action != Change.Equal) => Change.Mixed,
            _ => change
        };
        selectableCount = children.Count(c => c.Enabled);
        checkedCount = selectableCount;
        selected = Enabled;
    }

    public bool IsExpanded { get; set; }
    public bool IsHighlighted { get; set; }
    public string Path { get; }
    public string Name => System.IO.Path.GetFileName(Path);
    public Stamp? Left { get; }
    public Stamp? Right { get; private set; }
    public Change Action { get; private set; }
    public IReadOnlyList<SyncItem> Children { get; private set; }
    public IReadOnlyList<SyncItem> VisibleChildren { get; private set; }
    public bool Protected { get; }
    public bool Enabled => selectableCount > 0 || Action is Change.Create or Change.Replace or Change.Delete or Change.Equal;
    public bool? Selected
    {
        get => selected;
        set
        {
            if (!Enabled || value is not bool check || selected == check) return;
            var old = selected;
            SetBranch(check);
            Parent?.Update(old, selected);
        }
    }

    internal void Filter(IReadOnlySet<Change> hidden)
    {
        if (Children.Count == 0) return;
        foreach (var child in Children) child.Filter(hidden);
        UpdateVisible(hidden);
    }

    private bool IsVisible(IReadOnlySet<Change> hidden) =>
        VisibleChildren.Count > 0 || Action != Change.Mixed && !hidden.Contains(Action);

    internal bool Refresh(Dictionary<SyncItem, Stamp?> changes, IReadOnlySet<Change> hidden)
    {
        var changed = changes.TryGetValue(this, out var stamp);
        if (changed) Right = stamp;
        var removed = false;
        foreach (var child in Children)
        {
            if (changes.TryGetValue(child, out var value) && value == null) removed = true;
            else changed |= child.Refresh(changes, hidden);
        }
        if (!changed && !removed) return false;
        if (removed) Children = Children.Where(c => !changes.TryGetValue(c, out var value) || value != null).ToArray();
        if (Left != null && Right != null)
            Action = Children.Any(c => c.Action != Change.Equal) ? Change.Mixed : Change.Equal;
        if (Children.Count > 0 || removed) UpdateVisible(hidden);
        PropertyChanged?.Invoke(this, new(nameof(Right)));
        PropertyChanged?.Invoke(this, new(nameof(Action)));
        return true;
    }

    private void UpdateVisible(IReadOnlySet<Change> hidden)
    {
        var visible = hidden.Count == 0 ? Children : Children.Where(c => c.IsVisible(hidden)).ToArray();
        if (!VisibleChildren.SequenceEqual(visible))
        {
            VisibleChildren = visible;
            PropertyChanged?.Invoke(this, new(nameof(VisibleChildren)));
        }
        selectableCount = checkedCount = partialCount = 0;
        foreach (var child in VisibleChildren)
        {
            if (!child.Enabled) continue;
            selectableCount++;
            if (child.selected == true) checkedCount++;
            if (child.selected == null) partialCount++;
        }
        if (selectableCount > 0) selected = Aggregate();
        else if (!Enabled) selected = false;
        PropertyChanged?.Invoke(this, new(nameof(Enabled)));
        PropertyChanged?.Invoke(this, new(nameof(Selected)));
    }

    private void SetBranch(bool check)
    {
        foreach (var child in VisibleChildren)
            if (child.Enabled && child.selected != check) child.SetBranch(check);
        checkedCount = check ? selectableCount : 0;
        partialCount = 0;
        Set(check);
    }

    private bool? Aggregate() => partialCount > 0 || checkedCount > 0 && checkedCount < selectableCount ? null : checkedCount > 0;

    private void Update(bool? before, bool? after)
    {
        if (before == true) checkedCount--;
        if (after == true) checkedCount++;
        if (before is null) partialCount--;
        if (after is null) partialCount++;
        var old = selected;
        Set(Aggregate());
        if (old != selected) Parent?.Update(old, selected);
    }

    private void Set(bool? value)
    {
        selected = value;
        PropertyChanged?.Invoke(this, new(nameof(Selected)));
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}
