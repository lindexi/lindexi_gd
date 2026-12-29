using System;
using System.ComponentModel;

namespace DllNotificationDemo;

internal sealed class ModuleRow(long sequence, ModuleNotification notification, bool autoUnload, bool snapshotOnly = false) : INotifyPropertyChanged
{
    private bool _loaded = notification.Loaded;
    private bool _pending;

    public long Sequence { get; } = sequence;
    public DateTime ObservedAt { get; } = DateTime.Now;
    public string Name => notification.Name;
    public string Path => notification.Path;
    public string AddressText => $"0x{Address:X}";
    public uint Size => notification.Size;
    public bool CanConfigure => HasCompletePath;
    public bool CanUnload => _loaded && !_pending && CanConfigure;
    public bool AutoUnload { get; private set; } = autoUnload;
    public string Status { get; private set; } = snapshotOnly ? "已加载（快照）" :
        notification.Loaded ? "已加载" : "已卸载（未观察到加载）";
    public string LoadCheckStatus { get; private set; } = "未查询";
    internal nint Address => notification.Address;
    internal bool HasCompletePath => notification.CompletePath;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal void SetAutoUnload(bool enabled)
    {
        AutoUnload = enabled;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AutoUnload)));
    }

    internal void SetLoadCheckStatus(string status)
    {
        LoadCheckStatus = status;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(LoadCheckStatus)));
    }

    internal void BeginUnload(bool automatic)
    {
        _pending = true;
        SetStatus(automatic ? "正在自动释放" : "正在手动释放");
    }

    internal void EndUnload(string status)
    {
        _pending = false;
        if (_loaded)
            SetStatus(status);
    }

    internal void MarkUnloaded()
    {
        _loaded = false;
        SetStatus($"已加载 → 已卸载（{DateTime.Now:HH:mm:ss.fff}）");
    }

    internal void MarkReplaced()
    {
        _loaded = false;
        SetStatus("基址已复用（未观察到卸载）");
    }

    private void SetStatus(string status)
    {
        Status = status;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(Status)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanUnload)));
    }
}
