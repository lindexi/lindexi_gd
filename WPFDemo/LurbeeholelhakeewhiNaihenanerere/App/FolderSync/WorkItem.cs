using System.ComponentModel;
using System.Windows;
using FolderSync.Core;

namespace FolderSync;

internal enum Phase { Idle, Comparing, Review, Syncing, Completed, Failed }

internal sealed class WorkItem(SyncConfiguration configuration, string? file = null, bool dirty = false) : INotifyPropertyChanged
{
    internal SyncConfiguration Configuration { get; private set; } = configuration;
    internal string? FilePath { get; private set; } = file;
    internal bool Modified { get; private set; } = dirty;
    internal SyncPlan? Plan { get; set; }
    internal bool SettingsOpen { get; set; }
    internal double Offset { get; set; }
    internal Phase Phase { get; set; }
    internal string? Error { get; set; }
    internal string? LoadError { get; set; }
    internal string? Summary { get; set; }
    internal bool NoChanges { get; set; }
    internal CancellationTokenSource? Operation { get; set; }
    internal Task? Running { get; set; }
    internal SyncProgress? Progress { get; set; }
    internal bool Busy => Operation != null;
    internal bool Cancelled => Operation?.IsCancellationRequested == true;
    public string Name => Configuration.Name;
    public bool Unsaved => Modified || FilePath == null;
    public bool Available => LoadError == null;
    public bool CanSave => Available && Unsaved;
    public bool HasFile => FilePath != null;
    public bool IsRunning => Busy;
    public bool CanRemove => Phase != Phase.Syncing;
    public bool Success => Phase == Phase.Completed || Summary != null && Phase == Phase.Idle;
    public string Hint => string.Join(Environment.NewLine, new[] { Name, Configuration.Source, Configuration.Target, FilePath, LoadError ?? Error ?? Summary }.Where(s => !string.IsNullOrWhiteSpace(s)));
    public string Badge => !Available ? "⚠" : Cancelled ? Resource("Stopping") : Phase switch
    {
        Phase.Comparing => Resource("Scanning"),
        Phase.Syncing when Progress is { Stage: SyncStage.RestoreTime } => Resource("Restoring"),
        Phase.Syncing when Progress is { Total: > 0 } p => string.Format(Resource(p.Stage == SyncStage.Verify ? "VerifyBadge" : "SyncBadge"),
            (p.Completed + (p.FileSize > 0 ? (double)p.BytesCopied / p.FileSize : 0)) / p.Total),
        Phase.Syncing => Resource("Writing"),
        Phase.Failed => "⚠",
        _ => Success ? "✓" : ""
    };

    private static string Resource(string key) => (string)Application.Current.FindResource(key);

    internal void Edit(SyncConfiguration next, bool invalidate = false)
    {
        Configuration = next;
        Modified = true;
        if (invalidate) Reset();
        Notify();
    }

    internal void Reset()
    {
        Plan = null;
        NoChanges = false;
        Phase = Phase.Idle;
        Error = Summary = null;
        Offset = 0;
    }

    internal void Saved(string path)
    {
        FilePath = path;
        Modified = false;
        Notify();
    }

    internal void Notify() => PropertyChanged?.Invoke(this, new(null));
    public event PropertyChangedEventHandler? PropertyChanged;
}
