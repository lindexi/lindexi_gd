using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace FourierEpicycles.Wpf;

internal sealed class EpicycleView : FrameworkElement
{
    private static readonly Brush Background = MakeBrush(0x0C192B);
    private static readonly Brush Muted = MakeBrush(0xB3C6DF);
    private static readonly Brush Positive = MakeBrush(0x5EEAD4);
    private static readonly Brush Negative = MakeBrush(0xC4A5FF);
    private static readonly Brush Endpoint = MakeBrush(0xFCD888);
    private static readonly Pen GridPen = MakePen(MakeBrush(0x203451), 1);
    private static readonly Pen AxisPen = MakePen(MakeBrush(0x597391), 1);
    private static readonly Pen PositiveCircle = MakePen(MakeBrush(0x307672), 1);
    private static readonly Pen NegativeCircle = MakePen(MakeBrush(0x685487), 1);
    private static readonly Pen PositiveVector = MakePen(Positive, 1.25);
    private static readonly Pen NegativeVector = MakePen(Negative, 1.25);
    private static readonly Pen SelectedPositive = MakePen(Positive, 2.5);
    private static readonly Pen SelectedNegative = MakePen(Negative, 2.5);
    private static readonly Pen EndpointHalo = MakePen(Endpoint, 1);
    private static readonly Pen DcRing = MakePen(Muted, 1.5);
    private static readonly Typeface LabelTypeface = new("Segoe UI");

    private IReadOnlyList<RotorStep> _steps = [];
    private Point _dc;
    private int _selectedOrder;
    private bool _selectedOrderHasRadius;
    private double _extent = 0.5;

    internal void Update(float[] coefficients, double radians, int selectedOrder)
    {
        _steps = EpicycleGeometry.Evaluate(coefficients, radians);
        _dc = new Point(coefficients[0], coefficients[1]);
        _selectedOrder = selectedOrder;
        _selectedOrderHasRadius = false;
        double totalRadius = 0;
        foreach (RotorStep step in _steps)
        {
            totalRadius += step.Radius;
            _selectedOrderHasRadius |= step.Order == selectedOrder && step.Radius > 0;
        }

        // Every circle is at most the sum of the preceding radii and its own radius away from DC.
        _extent = Math.Max(0.5, totalRadius);
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        double width = RenderSize.Width;
        double height = RenderSize.Height;
        drawing.DrawRectangle(Background, null, new Rect(RenderSize));
        if (width < 80 || height < 100)
        {
            return;
        }

        var center = new Point(width / 2, (height - 48) / 2);
        double axisHalfSize = Math.Min(center.X, center.Y) - 24;
        double scale = axisHalfSize * 0.9 / _extent;
        DrawAxes(drawing, center, axisHalfSize);

        for (int layer = 0; layer < 4; layer++)
        {
            bool drawSelected = layer >= 2;
            bool drawVector = layer % 2 != 0;
            foreach (RotorStep step in _steps)
            {
                bool selected = step.Order == _selectedOrder;
                if (selected != drawSelected || step.Radius == 0)
                {
                    continue;
                }

                bool positive = step.Direction > 0;
                Point origin = Map(step.Center);
                if (drawVector)
                {
                    Pen pen = selected ? (positive ? SelectedPositive : SelectedNegative)
                        : (positive ? PositiveVector : NegativeVector);
                    DrawArrow(drawing, pen, origin, Map(step.Tip));
                }
                else
                {
                    Pen pen = selected ? (positive ? SelectedPositive : SelectedNegative)
                        : (positive ? PositiveCircle : NegativeCircle);
                    double radius = step.Radius * scale;
                    drawing.DrawEllipse(null, pen, origin, radius, radius);
                }
            }
        }

        if (!_selectedOrderHasRadius && _selectedOrder > 0 && _selectedOrder <= _steps.Count / 2)
        {
            Point selectedCenter = Map(_steps[2 * (_selectedOrder - 1)].Center);
            drawing.DrawEllipse(null, SelectedPositive, selectedCenter, 10, 10);
        }

        drawing.DrawEllipse(Background, DcRing, center, 4, 4);
        DrawLabel(drawing, "DC", Muted, new Point(center.X + 7, center.Y + 5));

        Point tip = _steps.Count == 0 ? center : Map(_steps[^1].Tip);
        drawing.DrawEllipse(null, EndpointHalo, tip, 7, 7);
        drawing.DrawEllipse(Endpoint, null, tip, 4, 4);
        DrawLegend(drawing, width, height);

        Point Map(Point point) => new(center.X + (point.X - _dc.X) * scale, center.Y + (point.Y - _dc.Y) * scale);
    }

    private void DrawAxes(DrawingContext drawing, Point center, double halfSize)
    {
        for (int i = -3; i <= 3; i++)
        {
            if (i == 0)
            {
                continue;
            }

            double offset = i * halfSize / 3;
            drawing.DrawLine(GridPen, new Point(center.X + offset, center.Y - halfSize),
                new Point(center.X + offset, center.Y + halfSize));
            drawing.DrawLine(GridPen, new Point(center.X - halfSize, center.Y + offset),
                new Point(center.X + halfSize, center.Y + offset));
        }

        var xEnd = new Point(center.X + halfSize, center.Y);
        var yEnd = new Point(center.X, center.Y + halfSize);
        DrawArrow(drawing, AxisPen, new Point(center.X - halfSize, center.Y), xEnd);
        DrawArrow(drawing, AxisPen, new Point(center.X, center.Y - halfSize), yEnd);
        DrawLabel(drawing, "X", Muted, new Point(xEnd.X + 5, xEnd.Y - 8));
        DrawLabel(drawing, "Y", Muted, new Point(yEnd.X + 5, yEnd.Y + 1));
    }

    private void DrawLegend(DrawingContext drawing, double width, double height)
    {
        string selection = string.Format(CultureInfo.CurrentCulture,
            EpicycleText.Get(_selectedOrderHasRadius ? "Selection" : "ZeroSelection"), _selectedOrder);
        DrawLegendRow(drawing, width, height - 44, EpicycleText.Get("Positive"), Positive,
            EpicycleText.Get("Negative"), Negative);
        DrawLegendRow(drawing, width, height - 24, selection, Muted, EpicycleText.Get("Endpoint"), Endpoint);
    }

    private void DrawLegendRow(DrawingContext drawing, double width, double top,
        string first, Brush firstBrush, string second, Brush secondBrush)
    {
        FormattedText firstText = FormatLabel(first, firstBrush);
        FormattedText secondText = FormatLabel(second, secondBrush);
        const double markerSpace = 12;
        const double gap = 18;
        double x = (width - firstText.Width - secondText.Width - 2 * markerSpace - gap) / 2;
        DrawItem(firstText, firstBrush, x);
        DrawItem(secondText, secondBrush, x + markerSpace + firstText.Width + gap);

        void DrawItem(FormattedText text, Brush brush, double left)
        {
            drawing.DrawEllipse(brush, null, new Point(left + 3, top + text.Height / 2), 3, 3);
            drawing.DrawText(text, new Point(left + markerSpace, top));
        }
    }

    private void DrawLabel(DrawingContext drawing, string text, Brush brush, Point position) =>
        drawing.DrawText(FormatLabel(text, brush), position);

    private FormattedText FormatLabel(string text, Brush brush) =>
        new(text, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight, LabelTypeface, 12, brush,
            VisualTreeHelper.GetDpi(this).PixelsPerDip);

    private static void DrawArrow(DrawingContext drawing, Pen pen, Point start, Point tip)
    {
        drawing.DrawLine(pen, start, tip);
        Vector delta = tip - start;
        double length = delta.Length;
        if (length < 4)
        {
            return;
        }

        Vector direction = delta / length;
        double headSize = Math.Min(length * 0.35, 7);
        Point headBase = tip - direction * headSize;
        var wing = new Vector(-direction.Y, direction.X) * (headSize * 0.5);
        drawing.DrawLine(pen, tip, headBase + wing);
        drawing.DrawLine(pen, tip, headBase - wing);
    }

    private static Brush MakeBrush(uint rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    private static Pen MakePen(Brush brush, double thickness)
    {
        var pen = new Pen(brush, thickness);
        pen.Freeze();
        return pen;
    }
}
