using System.Windows;
using System.Windows.Media;

namespace FourierLab;

internal sealed class TrajectoryView : FrameworkElement
{
    private const int ChunkSize = 24;
    private static readonly Pen GridPen = MakePen("#243752", 1);
    private static readonly Pen AxisPen = MakePen("#647D9C", 1);
    private static readonly Pen TracePen = MakePen("#4ADECA", 2.6);
    private static readonly Brush PlotBrush = MakeBrush("#101D31");
    private static readonly Brush MarkerBrush = MakeBrush("#FBBF24");
    private static readonly Pen MarkerPen = MakePen("#101D31", 2);
    private (double X, double Y)[] _samples = [];
    private Point[] _projected = [];
    private StreamGeometry[] _chunks = [];
    private DrawingGroup? _grid;
    private Size _cachedSize;
    private int _step;

    internal void SetSamples((double X, double Y)[] samples)
    {
        _samples = samples;
        _step = 0;
        _grid = null;
        InvalidateVisual();
    }

    internal void SetStep(int step)
    {
        _step = step;
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        if (_samples.Length == 0 || RenderSize.Width < 48 || RenderSize.Height < 48)
        {
            return;
        }

        if (_grid is null || _cachedSize != RenderSize)
        {
            BuildViewport();
        }

        context.DrawDrawing(_grid);
        int completeChunks = _step / ChunkSize;
        for (int i = 0; i < completeChunks; i++)
        {
            context.DrawGeometry(null, TracePen, _chunks[i]);
        }

        int tailStart = completeChunks * ChunkSize;
        if (tailStart < _step)
        {
            context.DrawGeometry(null, TracePen, BuildTrace(tailStart, _step));
        }

        context.DrawEllipse(MarkerBrush, MarkerPen, _projected[_step], 5.5, 5.5);
    }

    private void BuildViewport()
    {
        _cachedSize = RenderSize;
        Rect plot = new(16, 16, RenderSize.Width - 32, RenderSize.Height - 32);
        double minX = 0, minY = 0, maxX = 1, maxY = 1;
        foreach (var (x, y) in _samples)
        {
            minX = Math.Min(minX, x);
            minY = Math.Min(minY, y);
            maxX = Math.Max(maxX, x);
            maxY = Math.Max(maxY, y);
        }

        double centerX = (minX + maxX) / 2;
        double centerY = (minY + maxY) / 2;
        double scale = Math.Min(plot.Width / (maxX - minX), plot.Height / (maxY - minY)) * 0.9;
        double middleX = plot.Left + plot.Width / 2;
        double middleY = plot.Top + plot.Height / 2;
        double ProjectX(double x) => middleX + (x - centerX) * scale;
        double ProjectY(double y) => middleY + (y - centerY) * scale;

        _projected = new Point[_samples.Length];
        for (int i = 0; i < _samples.Length; i++)
        {
            _projected[i] = new Point(ProjectX(_samples[i].X), ProjectY(_samples[i].Y));
        }

        _chunks = new StreamGeometry[(_samples.Length - 1) / ChunkSize];
        for (int i = 0; i < _chunks.Length; i++)
        {
            _chunks[i] = BuildTrace(i * ChunkSize, (i + 1) * ChunkSize);
        }

        var grid = new DrawingGroup();
        using (DrawingContext drawing = grid.Open())
        {
            drawing.DrawRoundedRectangle(PlotBrush, null, new Rect(RenderSize), 10, 10);
            double target = 56 / scale;
            double unit = Math.Pow(10, Math.Floor(Math.Log10(target)));
            double interval = (target / unit) switch { <= 2 => 2 * unit, <= 5 => 5 * unit, _ => 10 * unit };
            double pixelStep = interval * scale;
            double axisX = ProjectX(0), axisY = ProjectY(0);
            for (double x = axisX - Math.Floor((axisX - plot.Left) / pixelStep) * pixelStep; x <= plot.Right; x += pixelStep)
            {
                drawing.DrawLine(GridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));
            }

            for (double y = axisY - Math.Floor((axisY - plot.Top) / pixelStep) * pixelStep; y <= plot.Bottom; y += pixelStep)
            {
                drawing.DrawLine(GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            }

            drawing.DrawLine(AxisPen, new Point(axisX, plot.Top), new Point(axisX, plot.Bottom));
            drawing.DrawLine(AxisPen, new Point(plot.Left, axisY), new Point(plot.Right, axisY));
        }

        grid.Freeze();
        _grid = grid;
    }

    private StreamGeometry BuildTrace(int start, int end)
    {
        var geometry = new StreamGeometry();
        using (StreamGeometryContext context = geometry.Open())
        {
            context.BeginFigure(_projected[start], isFilled: false, isClosed: false);
            for (int i = start + 1; i <= end; i++)
            {
                context.LineTo(_projected[i], isStroked: true, isSmoothJoin: true);
            }
        }

        geometry.Freeze();
        return geometry;
    }

    private static Pen MakePen(string color, double thickness)
    {
        var pen = new Pen(MakeBrush(color), thickness) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        pen.Freeze();
        return pen;
    }

    internal static Brush MakeBrush(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }
}
