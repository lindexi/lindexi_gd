using System.Diagnostics;
using System.IO;
using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCampus.MediaPlayer.MediaFoundation.Wpf.Tests;

[TestClass]
[DoNotParallelize]
public class VideoMatrixTests
{
    private enum Backend { D3DImageView, MediaEngineHwnd, MfPlayHwnd }

    /// <summary>逐个记录 Video1 样本在三种呈现路径下的实播结果。</summary>
    [TestMethod]
    public void RecordVideoCompatibility()
    {
        var root = GetRoot();
        var directory = Path.Combine(root, "Assets", "Video", "Video1");
        var samples = Directory.Exists(directory) ? Directory.GetFiles(directory) : Array.Empty<string>();
        if (samples.Length == 0) Assert.Inconclusive($"Directory={directory}");
        Array.Sort(samples, StringComparer.OrdinalIgnoreCase);
        var output = Directory.CreateDirectory(Path.Combine(root, "artifacts", "compatibility"));
        using var report = new StreamWriter(Path.Combine(output.FullName, "mf.txt")) { AutoFlush = true };
        var frames = output.CreateSubdirectory("frames");
        var failures = new List<string>();
        var excluded = new List<string>();
        foreach (var path in samples)
        {
            foreach (var backend in Enum.GetValues<Backend>())
            {
                var name = $"{Path.GetFileName(path)} {backend}";
                report.WriteLine($"[VideoMatrix][Start] {name}");
                try
                {
                    var probe = new Probe(path, backend, frames.FullName);
                    var thread = new Thread(probe.Run) { IsBackground = true };
                    thread.SetApartmentState(ApartmentState.STA);
                    thread.Start();
                    if (!thread.Join(TimeSpan.FromSeconds(15)))
                    {
                        failures.Add($"{name} Stage={probe.Stage} TimeoutMs=15000");
                        report.WriteLine($"[VideoMatrix][Hang] {failures[^1]}");
                        continue;
                    }
                    var result = $"{name} {probe.Result}";
                    report.WriteLine($"[VideoMatrix][Result] {result}");
                    if (probe.Playable) continue;
                    if (probe.UnsupportedAtOpen && IsRealMedia(path)) excluded.Add(name);
                    else failures.Add(result);
                }
                catch (Exception error)
                {
                    failures.Add($"{name} Exception={error}");
                    report.WriteLine($"[VideoMatrix][Exception] {failures[^1]}");
                }
            }
        }
        foreach (var name in excluded)
            report.WriteLine($"[VideoMatrix][Excluded] {name} Signature=.RMF HResult=0xC00D36C4");
        if (failures.Count != 0)
            Assert.Fail(string.Join(Environment.NewLine, failures));
    }

    private static bool IsRealMedia(string path)
    {
        using var stream = File.OpenRead(path);
        Span<byte> signature = stackalloc byte[4];
        return stream.ReadAtLeast(signature, signature.Length, throwOnEndOfStream: false) == signature.Length &&
            signature.SequenceEqual(".RMF"u8);
    }

    private static string GetRoot([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../.."));

    private sealed class Probe(string path, Backend backend, string frames)
    {
        private readonly Stopwatch _clock = Stopwatch.StartNew();
        private readonly List<string> _errors = [];
        private string _status = "Stopped";
        private long? _firstFrameMs;
        private bool? _hasVideo;
        private TimeSpan? _initial;
        private TimeSpan? _position;
        private TimeSpan? _duration;
        private TimeSpan? _played;
        private TimeSpan? _target;
        private bool? _changed;
        private bool? _firstUniform;
        private bool? _middleUniform;
        private string? _stageAtStop;
        internal volatile string Stage = "Initialize";
        private bool _onlyUnsupportedOpenErrors = true;
        internal bool Playable => _status == "Playable";
        internal bool UnsupportedAtOpen => _status is "Failed" or "Exception" && _stageAtStop == "Open" &&
            _initial is null && _onlyUnsupportedOpenErrors;

        private static bool IsUnsupportedStream(Exception error) => error is AggregateException aggregate
            ? aggregate.InnerExceptions.Count > 0 && aggregate.InnerExceptions.All(IsUnsupportedStream)
            : error.HResult == unchecked((int)0xC00D36C4) && error.InnerException is null;

        internal string Result => $"Status={_status} Stage={_stageAtStop ?? Stage} ElapsedMs={_clock.ElapsedMilliseconds} " +
            $"HasVideo={_hasVideo?.ToString() ?? "NA"} FirstFrameMs={_firstFrameMs?.ToString() ?? "NA"} " +
            $"Duration={_duration} Played={_played} Target={_target} Position={_position} " +
            $"Changed={_changed} FirstUniform={_firstUniform} MiddleUniform={_middleUniform} {string.Join(" ", _errors)}";

        internal void Run()
        {
            try
            {
                try { Play(); }
                finally
                {
                    Stage = "Shutdown";
                    Dispatcher.CurrentDispatcher.InvokeShutdown();
                }
            }
            catch (Exception error)
            {
                _status = "Exception";
                Record("Exception", error);
            }
        }

        private void Record(string action, Exception error)
        {
            _onlyUnsupportedOpenErrors &= Stage == "Open" && IsUnsupportedStream(error);
            _errors.Add($"{action}=0x{error.HResult:X8} {error.ToString().ReplaceLineEndings(" ")}");
        }

        private int[] Capture(D3DImage image, string label, out bool? uniform)
        {
            var width = image.PixelWidth;
            var height = image.PixelHeight;
            var visual = new DrawingVisual();
            using (var context = visual.RenderOpen())
                context.DrawImage(image, new Rect(0, 0, width, height));
            var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
            bitmap.Render(visual);
            var pixels = new int[width * height];
            bitmap.CopyPixels(pixels, width * 4, 0);
            uniform = pixels.All(pixel => (pixel & 0xFFFFFF) == (pixels[0] & 0xFFFFFF));
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bitmap));
            using var stream = File.Create(Path.Combine(frames, $"{Path.GetFileName(path)}.{label}.png"));
            encoder.Save(stream);
            return pixels;
        }

        private void Play()
        {
            var frame = new DispatcherFrame();
            var timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(100) };
            var window = new Window { Width = 480, Height = 320 };
            using var image = backend == Backend.D3DImageView ? new D3DImageView() : null;
            using var host = image is null ? new HwndView
            {
                PlaybackEngine = backend == Backend.MfPlayHwnd ? HwndPlaybackEngine.MfPlay : HwndPlaybackEngine.MediaEngine
            } : null;
            int[]? first = null;
            var surface = image?.Source as D3DImage;
            var updated = false;
            var reached = false;
            void OnUpdated(object? sender, EventArgs args) => updated = true;
            bool CanCapture() => image!.HasVideo && updated && surface is
                { IsFrontBufferAvailable: true, PixelWidth: > 0, PixelHeight: > 0 };
            TimeSpan seekStart = default;
            TimeSpan beforeSeek = default;
            TimeSpan Position() => image?.Position ?? host!.Position;

            void Stop(string status, Exception? error = null)
            {
                if (error is not null) Record(status, error);
                if (!frame.Continue && (error is null || _status != "Playable")) return;
                _stageAtStop = Stage;
                _status = status;
                frame.Continue = false;
            }

            void Open(object sender, RoutedEventArgs args)
            {
                Stage = "Open";
                try
                {
                    if (image is not null) image.Open(path);
                    else host!.Open(path);
                }
                catch (Exception error) { Stop("Exception", error); }
            }

            void Opened(object? sender, EventArgs args)
            {
                Stage = "Play";
                _initial = Position();
                _hasVideo = image?.HasVideo;
                if (image is not null) image.Play();
                else host!.Play();
                Stage = "Playback";
            }

            void CheckProgress(object? sender, EventArgs args)
            {
                if (_clock.Elapsed >= TimeSpan.FromSeconds(10))
                {
                    Stop(_hasVideo == false ? "NoVideoTimeout" : "Timeout");
                    return;
                }
                if (!_initial.HasValue) return;
                _hasVideo = image?.HasVideo;
                if (_hasVideo == false) return;
                _position = Position();
                _duration ??= image is null ? host!.Duration : image.Duration;
                if (_target is null)
                {
                    _played = _position - _initial;
                    if (image is not null && first is null)
                    {
                        if (!_firstFrameMs.HasValue || !CanCapture()) return;
                        first = Capture(surface!, "First", out _firstUniform);
                    }
                    if (_played < TimeSpan.FromSeconds(1)) return;
                    if (_duration is not { Ticks: > 0 } duration)
                    {
                        Stop("NoDuration");
                        return;
                    }
                    Stage = "Seek";
                    _target = duration / 2;
                    beforeSeek = _position.Value;
                    seekStart = _clock.Elapsed;
                    if (image is not null) image.Seek(_target.Value);
                    else host!.Seek(_target.Value);
                    return;
                }
                var elapsed = _clock.Elapsed - seekStart;
                if (!reached)
                {
                    if (_position < _target || _position > _target + TimeSpan.FromSeconds(1)) return;
                    if ((_target.Value - beforeSeek).Duration() > TimeSpan.FromSeconds(1) &&
                        (_position.Value - beforeSeek - elapsed).Duration() < TimeSpan.FromMilliseconds(250)) return;
                    // 位置达标和新纹理提交是两个异步事件，分别确认。
                    reached = true;
                    updated = false;
                    return;
                }
                if (elapsed.TotalMilliseconds < 250 || _position < _target) return;
                if (image is not null)
                {
                    if (!CanCapture()) return;
                    var middle = Capture(surface!, "Middle", out _middleUniform);
                    _changed = !middle.AsSpan().SequenceEqual(first);
                }
                Stop(_clock.Elapsed >= TimeSpan.FromSeconds(10) ? "Timeout" : "Playable");
            }

            void Failed(object? sender, Exception error) => Stop("Failed", error);
            void Warning(object? sender, Exception error) => Record("Warning", error);
            void Ended(object? sender, EventArgs args)
            {
                CheckProgress(sender, args);
                Stop(_hasVideo == false ? "NoVideo" : "Ended");
            }

            window.Dispatcher.UnhandledException += (_, e) =>
            {
                e.Handled = true;
                Stop("Exception", e.Exception);
            };
            try
            {
                if (image is not null)
                {
                    surface!.Changed += OnUpdated;
                    window.Content = image;
                    image.Loaded += Open;
                    image.Opened += Opened;
                    image.Failed += Failed;
                    image.Warning += Warning;
                    image.Ended += Ended;
                    image.FirstFramePresented += (_, _) =>
                    {
                        _firstFrameMs = _clock.ElapsedMilliseconds;
                        _hasVideo = image.HasVideo;
                        if (!image.HasVideo) Stop("NoVideo");
                    };
                }
                else
                {
                    window.Content = host;
                    host!.Loaded += Open;
                    host.Opened += Opened;
                    host.Failed += Failed;
                    host.Warning += Warning;
                    host.Ended += Ended;
                }
                timer.Tick += CheckProgress;
                timer.Start();
                Stage = "Show";
                window.Show();
                Dispatcher.PushFrame(frame);
            }
            finally
            {
                _stageAtStop ??= Stage;
                Stage = "Close";
                timer.Stop();
                if (surface is not null) surface.Changed -= OnUpdated;
                window.Close();
                Stage = "Dispose";
            }
        }
    }
}
