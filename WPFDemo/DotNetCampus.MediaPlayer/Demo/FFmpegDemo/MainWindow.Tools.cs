using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using MediaPlayerDemo;
using MediaPlayerDemo.Subtitles;
using Microsoft.Win32;

namespace FFmpegDemo;

public partial class MainWindow
{
    private SessionLog? _log;
    private CancellationTokenSource? _loading;
    private IReadOnlyList<Cue> _cues = [];
    private IReadOnlyList<SubtitleTrack> _tracks = [];
    private TimeSpan _delay;

    public bool ShowCaptions => HasSession && _cues.Count != 0;
    public string CaptionText { get; private set; } = string.Empty;

    private ContextMenu MenuFor(string button)
    {
        var menu = new ContextMenu { PlacementTarget = Part<Button>(button), Placement = PlacementMode.Top };
        menu.SetResourceReference(Control.BackgroundProperty, "PlayerControlBackgroundBrush");
        menu.SetResourceReference(Control.ForegroundProperty, "PlayerForegroundBrush");
        return menu;
    }

    private static void AddItem(ContextMenu menu, string label, RoutedEventHandler clicked, bool enabled = true)
    {
        var item = new MenuItem { Header = label, IsEnabled = enabled };
        item.SetBinding(Control.ForegroundProperty, new Binding(nameof(Foreground)) { Source = menu });
        item.Click += clicked;
        menu.Items.Add(item);
    }

    private void ShowMore()
    {
        var menu = MenuFor("More");
        var text = Lang.Current;
        var recent = new MenuItem { Header = text.RecentMedia.ToString(), IsEnabled = _recent.Count > 0 };
        foreach (string path in _recent)
        {
            var label = new TextBlock { Text = Path.GetFileName(path), MaxWidth = 280, TextTrimming = TextTrimming.CharacterEllipsis };
            var entry = new MenuItem { Header = label, ToolTip = path };
            entry.Click += (_, _) => Open(path);
            recent.Items.Add(entry);
        }
        menu.Items.Add(recent);
        menu.Items.Add(new Separator());
        AddItem(menu, text.Diagnostics, (_, _) => Attempt("Diagnostics", ShowDiagnostics));
        AddItem(menu, text.Feedback, (_, _) => RevealLog(true));
        AddItem(menu, text.OpenLogFolder, (_, _) => RevealLog(false));
        menu.IsOpen = true;
    }

    private void ShowDiagnostics()
    {
        var text = Lang.Current;
        string state = _state switch
        {
            State.Opening => text.StateOpening,
            State.Playing => text.StatePlaying,
            State.Paused => text.StatePaused,
            State.Stopped => text.StateStopped,
            State.Ended => text.StateEnded,
            State.Failed => text.StateFailed,
            _ => text.StateEmpty
        };
        string rendering = _state switch
        {
            State.Opening => text.RenderingPending,
            _ when !HasSession => text.RenderingIdle,
            _ when !Player.HasVideo => text.RenderingAudioOnly,
            _ when !_presented => text.RenderingPending,
            _ when Player.IsSoftwareRendering => text.RenderingSoftware,
            _ => text.RenderingHardware
        };
        string report = text.DiagnosticsReport.ToString(DateTimeOffset.Now.ToString("O"), RuntimeInformation.OSDescription,
            RuntimeInformation.ProcessArchitecture.ToString(), Environment.Version.ToString(), rendering, state, TimeText,
            _failure?.GetType().FullName ?? text.NoFailure.ToString());
        MessageBox.Show(this, report, text.Diagnostics, MessageBoxButton.OK, MessageBoxImage.Information);
    }

    private void StartLog()
    {
        try
        {
            var folder = Directory.CreateDirectory(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FFmpegDemo"));
            _log = new SessionLog(Path.Combine(folder.FullName, $"{DateTime.Now:yyyyMMdd-HHmmss-fff}-{Environment.ProcessId}.log"));
            Trace.Listeners.Add(_log);
            Trace.WriteLine($"[FFmpegDemo][Start] RootPath={FFmpeg.AutoGen.ffmpeg.RootPath}");
        }
        catch (Exception error) { Report("StartLog", error, Lang.Current.FeedbackFailed); }
    }

    private void EndLog()
    {
        if (_log == null) return;
        Trace.Listeners.Remove(_log);
        Attempt("EndLog", _log.Dispose);
    }

    private void RevealLog(bool select) => Attempt("RevealLog", () =>
    {
        if (_log == null) throw new FileNotFoundException();
        _log.Flush();
        string file = _log.FileName;
        string arguments = select ? $"/select,\"{file}\"" : $"\"{Path.GetDirectoryName(file)}\"";
        string explorer = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe");
        using var process = Process.Start(new ProcessStartInfo(explorer, arguments) { UseShellExecute = false });
        Notice(string.Empty);
    }, Lang.Current.FeedbackFailed);

    private void ShowSubtitles()
    {
        var menu = MenuFor("Subtitles");
        var text = Lang.Current;
        bool loaded = _cues.Count != 0;
        if (loaded)
        {
            var offset = text.SubtitleOffset.ToString(_delay.TotalSeconds.ToString("+0.0;-0.0;0.0"));
            menu.Items.Add(new MenuItem { Header = offset, IsEnabled = false });
        }
        bool available = HasSession && _loading == null;
        AddItem(menu, text.SubtitleLoad, async (_, _) => await LoadCaptionsAsync(embedded: false), available);
        AddItem(menu, text.SubtitleEmbedded, async (_, _) => await LoadCaptionsAsync(embedded: true), available);
        AddItem(menu, text.SubtitleClear, (_, _) =>
        {
            CancelLoad();
            SetCaptions([]);
        }, loaded);
        menu.Items.Add(new Separator());
        AddItem(menu, text.SubtitleEarlier, (_, _) => SetDelay(_delay - TimeSpan.FromMilliseconds(500)), loaded);
        AddItem(menu, text.SubtitleLater, (_, _) => SetDelay(_delay + TimeSpan.FromMilliseconds(500)), loaded);
        AddItem(menu, text.SubtitleReset, (_, _) => SetDelay(TimeSpan.Zero), loaded && _delay != TimeSpan.Zero);
        menu.IsOpen = true;
    }

    private async Task LoadCaptionsAsync(bool embedded)
    {
        if (_closed || _loading != null || !HasSession || _source is not { } source) return;
        using var cancellation = new CancellationTokenSource();
        _loading = cancellation;
        var token = cancellation.Token;
        try
        {
            if (embedded)
            {
                if (_tracks.Count == 0)
                {
                    var tracks = await EmbeddedSubtitleReader.LoadAsync(source, token);
                    token.ThrowIfCancellationRequested();
                    _tracks = tracks;
                }
                if (_tracks.Count == 0) Notice(Lang.Current.SubtitleMissing);
                else ShowTracks(_tracks);
                return;
            }

            var dialog = new OpenFileDialog { Title = Lang.Current.Subtitles, Filter = Lang.Current.SubtitleFilter, AddExtension = false };
            if (dialog.ShowDialog(this) != true) return;
            token.ThrowIfCancellationRequested();
            string path = dialog.FileName;
            Trace.WriteLine($"[FFmpegDemo][LoadCaptions] Path={path}");
            if (new FileInfo(path).Length > 4 * 1024 * 1024) throw new InvalidDataException(Lang.Current.SubtitleSize);
            var cues = await Task.Run(() => SubtitleReader.LoadAsync(path, token), token);
            token.ThrowIfCancellationRequested();
            if (cues.Count == 0) throw new InvalidDataException(Lang.Current.SubtitleInvalid);
            SetCaptions(cues);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Trace.WriteLine("[FFmpegDemo][CancelCaptions]");
        }
        catch (Exception error)
        {
            if (token.IsCancellationRequested) Trace.WriteLine($"[FFmpegDemo][CancelCaptions] {error}");
            else Report("LoadCaptions", error, Lang.Current.SubtitleLoadFailed);
        }
        finally
        {
            if (_loading == cancellation) _loading = null;
        }
    }

    private void ShowTracks(IReadOnlyList<SubtitleTrack> tracks)
    {
        var menu = MenuFor("Subtitles");
        foreach (var track in tracks)
        {
            string label = string.IsNullOrWhiteSpace(track.Language) ? track.Name : $"{track.Name} ({track.Language})";
            var item = new MenuItem
            {
                Header = new TextBlock { Text = $"{menu.Items.Count + 1}. {label}" },
                IsChecked = ReferenceEquals(_cues, track.Cues)
            };
            item.Click += (_, _) =>
            {
                if (_closed || !HasSession || !ReferenceEquals(_tracks, tracks)) return;
                Trace.WriteLine($"[FFmpegDemo][SelectTrack] Source={_source} Name={track.Name} Language={track.Language}");
                if (!ReferenceEquals(_cues, track.Cues)) SetCaptions(track.Cues);
            };
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void CancelLoad()
    {
        if (_loading is not { } pending) return;
        _loading = null;
        Attempt("CancelCaptions", pending.Cancel);
    }

    private void SetCaptions(IReadOnlyList<Cue> cues)
    {
        _cues = cues;
        Notice(string.Empty);
        Changed(nameof(ShowCaptions));
        SetDelay(TimeSpan.Zero);
    }

    private void SetDelay(TimeSpan delay)
    {
        _delay = delay;
        Trace.WriteLine($"[FFmpegDemo][SubtitleDelay] Delay={delay}");
        UpdateCaption(Player.Position);
    }

    private void UpdateCaption(TimeSpan position)
    {
        var caption = ShowCaptions && _state != State.Ended ? SubtitleCue.At(_cues, position - _delay) : string.Empty;
        if (caption == CaptionText) return;
        CaptionText = caption;
        Changed(nameof(CaptionText));
    }
}
