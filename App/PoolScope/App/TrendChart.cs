#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;

namespace PoolScope;

/// <summary>显示指定本地时间窗口内的容量趋势。</summary>
public sealed class TrendChart : FrameworkElement
{
    private static readonly Brush BackgroundBrush = CreateBrush(0xFB, 0xFC, 0xFE);
    private static readonly Brush LabelBrush = CreateBrush(0x47, 0x55, 0x69);
    private static readonly Brush LineBrush = CreateBrush(0x25, 0x63, 0xEB);
    private static readonly Brush AreaBrush = CreateBrush(0xDB, 0xEA, 0xFE);
    private static readonly Pen GridPen = CreatePen(CreateBrush(0xE2, 0xE8, 0xF0), 1);
    private static readonly Pen LinePen = CreatePen(LineBrush, 2);
    private static readonly Pen HoverPen = CreatePen(CreateBrush(0x94, 0xA3, 0xB8), 1);
    private static readonly Typeface LabelTypeface = new("Segoe UI");

    private readonly ToolTip _pointToolTip = new()
    {
        Placement = PlacementMode.Relative,
        IsHitTestVisible = false
    };
    private List<(DateTime Time, long Bytes)> _points = new();
    private DateTime _start;
    private DateTime _end;
    private double _capacityStep = 1;
    private int _capacityIntervals = 1;
    private int _hoverIndex = -1;

    /// <summary>初始化趋势图及其悬浮提示。</summary>
    public TrendChart()
    {
        _pointToolTip.PlacementTarget = this;
        Unloaded += (_, _) => RefreshHover(null);
    }

    internal void Update(IReadOnlyList<(DateTime Time, long Bytes)> points, DateTime end, TimeSpan window)
    {
        ArgumentNullException.ThrowIfNull(points);
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(window, TimeSpan.Zero);

        _end = end;
        _start = end.AddTicks(-Math.Min(end.Ticks, window.Ticks));

        var visiblePoints = new List<(DateTime Time, long Bytes)>();
        long peak = 0;
        foreach (var point in points)
        {
            if (point.Time < _start || point.Time > _end)
                continue;

            visiblePoints.Add(point);
            peak = Math.Max(peak, point.Bytes);
        }

        visiblePoints.Sort(static (left, right) => left.Time.CompareTo(right.Time));
        _points = visiblePoints;

        var rawStep = Math.Max(1, peak / 4d);
        var magnitude = Math.Pow(10, Math.Floor(Math.Log10(rawStep)));
        var normalized = rawStep / magnitude;
        _capacityStep = magnitude * (normalized <= 1 ? 1 : normalized <= 2 ? 2 : normalized <= 5 ? 5 : 10);
        _capacityIntervals = Math.Max(1, (int)Math.Ceiling(peak / _capacityStep));

        _hoverIndex = -1;
        RefreshHover(IsMouseOver ? Mouse.GetPosition(this) : null);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        if (ActualWidth <= 0 || ActualHeight <= 0)
            return;

        drawingContext.DrawRectangle(BackgroundBrush, null, new Rect(RenderSize));

        var plot = GetPlot();
        if (!plot.IsEmpty)
            DrawGrid(drawingContext, plot);

        if (_points.Count > 0 && !plot.IsEmpty)
        {
            DrawTrend(drawingContext, plot);

            if (_hoverIndex >= 0)
            {
                var marker = ToPosition(plot, _points[_hoverIndex]);
                drawingContext.DrawLine(HoverPen, new Point(marker.X, plot.Top), new Point(marker.X, plot.Bottom));
                drawingContext.DrawEllipse(Brushes.White, LinePen, marker, 4, 4);
            }
        }
        else if (_points.Count == 0)
        {
            var text = CreateLabel("暂无数据");
            var center = plot.IsEmpty ? new Point(ActualWidth / 2, ActualHeight / 2) :
                new Point(plot.Left + plot.Width / 2, plot.Top + plot.Height / 2);
            drawingContext.DrawText(text, new Point(Math.Max(0, center.X - text.Width / 2),
                Math.Max(0, center.Y - text.Height / 2)));
        }
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        if (RefreshHover(e.GetPosition(this)))
            InvalidateVisual();
    }

    protected override void OnMouseLeave(MouseEventArgs e)
    {
        base.OnMouseLeave(e);
        if (RefreshHover(null))
            InvalidateVisual();
    }

    private Rect GetPlot()
    {
        var labelWidth = 0d;
        for (var i = 0; i <= _capacityIntervals; i++)
            labelWidth = Math.Max(labelWidth, CreateLabel(FormatCapacity(i * _capacityStep)).Width);

        var left = Math.Ceiling(labelWidth) + 16;
        const double top = 12;
        const double right = 12;
        const double bottom = 26;
        return ActualWidth > left + right && ActualHeight > top + bottom
            ? new Rect(left, top, ActualWidth - left - right, ActualHeight - top - bottom)
            : Rect.Empty;
    }

    private void DrawGrid(DrawingContext context, Rect plot)
    {
        var verticalLabelStride = (int)Math.Clamp(Math.Ceiling(16 * _capacityIntervals / plot.Height), 1, _capacityIntervals + 1);
        for (var i = 0; i <= _capacityIntervals; i++)
        {
            var y = plot.Bottom - plot.Height * i / _capacityIntervals;
            context.DrawLine(GridPen, new Point(plot.Left, y), new Point(plot.Right, y));
            if (i % verticalLabelStride == 0)
            {
                var text = CreateLabel(FormatCapacity(i * _capacityStep));
                context.DrawText(text, new Point(plot.Left - text.Width - 8, Math.Max(0, y - text.Height / 2)));
            }
        }

        if (_start == _end)
            return;

        var duration = _end - _start;
        var format = _start.Date != _end.Date ? "MM-dd HH:mm" :
            duration < TimeSpan.FromMinutes(10) ? "HH:mm:ss" : "HH:mm";
        var labelWidth = CreateLabel(_end.ToString(format, CultureInfo.CurrentCulture)).Width;
        var intervals = (int)Math.Clamp(Math.Floor(plot.Width / (labelWidth + 24)), 1, 6);
        var lastLabelRight = 0d;
        for (var i = 0; i <= intervals; i++)
        {
            var x = plot.Left + plot.Width * i / intervals;
            context.DrawLine(GridPen, new Point(x, plot.Top), new Point(x, plot.Bottom));

            var ticks = duration.Ticks;
            var time = _start.AddTicks(ticks / intervals * i + ticks % intervals * i / intervals);
            var text = CreateLabel(time.ToString(format, CultureInfo.CurrentCulture));
            var labelX = Math.Clamp(x - text.Width / 2, 0, Math.Max(0, ActualWidth - text.Width));
            if (labelX >= lastLabelRight && text.Width <= ActualWidth)
            {
                context.DrawText(text, new Point(labelX, plot.Bottom + 6));
                lastLabelRight = labelX + text.Width + 6;
            }
        }
    }

    private void DrawTrend(DrawingContext context, Rect plot)
    {
        var first = ToPosition(plot, _points[0]);
        if (_points.Count == 1)
        {
            context.DrawEllipse(LineBrush, null, first, 3, 3);
            return;
        }

        var area = new StreamGeometry();
        using (var geometry = area.Open())
        {
            geometry.BeginFigure(new Point(first.X, plot.Bottom), isFilled: true, isClosed: false);
            geometry.LineTo(first, isStroked: false, isSmoothJoin: false);
            var last = first;
            for (var i = 1; i < _points.Count; i++)
            {
                last = ToPosition(plot, _points[i]);
                geometry.LineTo(last, isStroked: true, isSmoothJoin: true);
            }

            geometry.LineTo(new Point(last.X, plot.Bottom), isStroked: false, isSmoothJoin: false);
        }

        context.DrawGeometry(AreaBrush, LinePen, area);
    }

    private Point ToPosition(Rect plot, (DateTime Time, long Bytes) point)
    {
        var duration = _end.Ticks - _start.Ticks;
        var x = duration == 0 ? plot.Right : plot.Left + plot.Width * ((point.Time.Ticks - _start.Ticks) / (double)duration);
        var y = plot.Bottom - plot.Height * (Math.Max(0, point.Bytes) / (_capacityIntervals * _capacityStep));
        return new Point(x, y);
    }

    private bool RefreshHover(Point? position)
    {
        var index = -1;
        var plot = Rect.Empty;
        if (position is Point mouse && _points.Count > 0)
        {
            plot = GetPlot();
            if (plot.Contains(mouse))
            {
                var duration = _end.Ticks - _start.Ticks;
                var fraction = Math.Clamp((mouse.X - plot.Left) / plot.Width, 0, 1);
                var ticks = _start.Ticks + Math.Min(duration, (long)(fraction * duration));
                index = FindNearest(ticks);
            }
        }

        var changed = index != _hoverIndex;
        _hoverIndex = index;
        if (index < 0)
        {
            _pointToolTip.IsOpen = false;
        }
        else if (changed || !_pointToolTip.IsOpen)
        {
            var point = _points[index];
            var time = point.Time.ToString("yyyy-MM-dd HH:mm:ss.FFFFFFF", CultureInfo.CurrentCulture);
            _pointToolTip.Content = $"{time}\n{point.Bytes:N0} 字节";
            _pointToolTip.HorizontalOffset = ToPosition(plot, point).X + 10;
            _pointToolTip.VerticalOffset = plot.Top + 6;
            _pointToolTip.IsOpen = true;
        }

        return changed;
    }

    private int FindNearest(long ticks)
    {
        var lower = 0;
        var upper = _points.Count - 1;
        while (lower < upper)
        {
            var middle = lower + (upper - lower) / 2;
            if (_points[middle].Time.Ticks < ticks)
                lower = middle + 1;
            else
                upper = middle;
        }

        if (lower > 0 && ticks - _points[lower - 1].Time.Ticks <= _points[lower].Time.Ticks - ticks)
            return lower - 1;

        return lower;
    }

    private FormattedText CreateLabel(string text) => new(text, CultureInfo.CurrentCulture,
        FlowDirection.LeftToRight, LabelTypeface, 11, LabelBrush, VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static string FormatCapacity(double bytes) => bytes switch
    {
        >= 1L << 60 => $"{bytes / (1L << 60):0.##} EiB",
        >= 1L << 50 => $"{bytes / (1L << 50):0.##} PiB",
        >= 1L << 40 => $"{bytes / (1L << 40):0.##} TiB",
        >= 1L << 30 => $"{bytes / (1L << 30):0.##} GiB",
        >= 1L << 20 => $"{bytes / (1L << 20):0.##} MiB",
        >= 1L << 10 => $"{bytes / (1L << 10):0.##} KiB",
        _ => $"{bytes:0} B"
    };

    private static SolidColorBrush CreateBrush(byte red, byte green, byte blue)
    {
        var brush = new SolidColorBrush(Color.FromRgb(red, green, blue));
        brush.Freeze();
        return brush;
    }

    private static Pen CreatePen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }
}
