using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace WindowFPS;

internal sealed class FrameRateChart : FrameworkElement
{
    private static readonly TimeSpan HistoryDuration = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan AverageDuration = TimeSpan.FromSeconds(5);
    private static readonly Pen GridPen = CreatePen(Color.FromArgb(75, 110, 127, 148), 1);
    private static readonly Pen SubmitPen = CreatePen(Color.FromRgb(0, 101, 196), 2);
    private static readonly Pen CapturePen = CreatePen(Color.FromRgb(96, 103, 114), 2);
    private readonly Queue<(long Timestamp, double? Submit, double? Capture)> _samples = new();
    private readonly List<double> _percentileSamples = new();
    private long _now;

    internal (double? P90, double? Average, double? Peak) Submit { get; private set; }
    internal (double? P90, double? Average, double? Peak) Capture { get; private set; }
    internal double Scale { get; private set; } = 30;

    internal void AddSample(double? submit, double? capture)
    {
        _now = Stopwatch.GetTimestamp();
        _samples.Enqueue((_now, submit, capture));
        while (_samples.TryPeek(out var oldest) && Stopwatch.GetElapsedTime(oldest.Timestamp, _now) > HistoryDuration)
        {
            _samples.Dequeue();
        }

        Submit = Summarize(true);
        Capture = Summarize(false);
        var peak = Math.Max(Submit.Peak ?? 0, Capture.Peak ?? 0);
        Scale = Math.Max(30, Math.Ceiling(peak / 30) * 30);
        InvalidateVisual();
    }

    internal void Reset()
    {
        _samples.Clear();
        Submit = Capture = default;
        Scale = 30;
        InvalidateVisual();
    }

    private (double? P90, double? Average, double? Peak) Summarize(bool submit)
    {
        _percentileSamples.Clear();
        double total = 0;
        var count = 0;
        foreach (var sample in _samples)
        {
            if ((submit ? sample.Submit : sample.Capture) is not double fps)
            {
                continue;
            }

            _percentileSamples.Add(fps);
            if (Stopwatch.GetElapsedTime(sample.Timestamp, _now) <= AverageDuration)
            {
                total += fps;
                count++;
            }
        }

        if (_percentileSamples.Count == 0)
        {
            return default;
        }

        _percentileSamples.Sort();
        var rank = (int)Math.Ceiling(_percentileSamples.Count * 0.9);
        return (_percentileSamples[rank - 1], count == 0 ? null : total / count, _percentileSamples[^1]);
    }

    protected override void OnRender(DrawingContext context)
    {
        var width = RenderSize.Width;
        var height = RenderSize.Height;
        for (var i = 0; i <= 2; i++)
        {
            var x = width * i / 2;
            var y = height * i / 2;
            context.DrawLine(GridPen, new Point(0, y), new Point(width, y));
            context.DrawLine(GridPen, new Point(x, 0), new Point(x, height));
        }

        DrawSeries(context, false, CapturePen);
        DrawSeries(context, true, SubmitPen);
    }

    private void DrawSeries(DrawingContext context, bool submit, Pen pen)
    {
        Point? previous = null;
        long previousTimestamp = 0;
        foreach (var sample in _samples)
        {
            if ((submit ? sample.Submit : sample.Capture) is not double fps)
            {
                previous = null;
                continue;
            }

            var age = Stopwatch.GetElapsedTime(sample.Timestamp, _now);
            var point = new Point(RenderSize.Width * (1 - age.TotalSeconds / HistoryDuration.TotalSeconds),
                RenderSize.Height * (1 - fps / Scale));
            if (previous is Point start && Stopwatch.GetElapsedTime(previousTimestamp, sample.Timestamp) <= TimeSpan.FromMilliseconds(750))
            {
                context.DrawLine(pen, start, point);
            }
            else
            {
                context.DrawEllipse(pen.Brush, null, point, 1, 1);
            }
            previous = point;
            previousTimestamp = sample.Timestamp;
        }
    }

    private static Pen CreatePen(Color color, double thickness)
    {
        var pen = new Pen(new SolidColorBrush(color), thickness);
        pen.Freeze();
        return pen;
    }
}
