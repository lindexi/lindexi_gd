using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace FourierProjections.Wpf;

internal sealed class ProjectionView : FrameworkElement
{
    private static readonly Brush Background = MakeBrush(0x0C192B);
    private static readonly Brush Card = MakeBrush(0x12233A);
    private static readonly Brush TextBrush = MakeBrush(0xEDF5FF);
    private static readonly Brush Muted = MakeBrush(0xB3C6DF);
    private static readonly Brush XAccent = MakeBrush(0x5EEAD4);
    private static readonly Brush YAccent = MakeBrush(0xB9ABFF);
    private static readonly Brush TotalBrush = MakeBrush(0xFCD888);
    private static readonly Pen AxisPen = MakePen(MakeBrush(0x597391), 1);
    private static readonly Pen TickPen = MakePen(MakeBrush(0x314762), 1);
    private static readonly Pen DcPen = MakePen(Muted, 1.5);
    private static readonly Pen XCircle = MakePen(MakeBrush(0x397977), 1);
    private static readonly Pen YCircle = MakePen(MakeBrush(0x605787), 1);
    private static readonly Pen XSelected = MakePen(XAccent, 2);
    private static readonly Pen YSelected = MakePen(YAccent, 2);
    private static readonly Pen XDrop = MakePen(XAccent, 1.2, DashStyles.Dash);
    private static readonly Pen YDrop = MakePen(YAccent, 1.2, DashStyles.Dash);
    private static readonly Pen TotalPen = MakePen(TotalBrush, 1);
    private static readonly Typeface LabelTypeface = new("Segoe UI");

    private ProjectionStep[] _steps = [];
    private Point _dc;
    private Point _total;
    private int _selectedIndex;
    private double _minimum;
    private double _maximum;
    private double _maxRadius;

    internal void Update(float[] coefficients, double radians, int selectedOrder)
    {
        int stepCount = (coefficients.Length - 2) / 2;
        if (_steps.Length != stepCount)
        {
            _steps = new ProjectionStep[stepCount];
        }

        _total = ProjectionGeometry.Evaluate(coefficients, radians, _steps);
        _dc = new Point(coefficients[0], coefficients[1]);
        _selectedIndex = selectedOrder - 1;
        double xExtent = 0;
        double yExtent = 0;
        _maxRadius = 0;
        for (int i = 0; i < _steps.Length; i += 2)
        {
            double xRadius = _steps[i].Radius;
            double yRadius = _steps[i + 1].Radius;
            xExtent += xRadius;
            yExtent += yRadius;
            _maxRadius = Math.Max(_maxRadius, Math.Max(xRadius, yRadius));
        }

        // 各阶即使相互抵消，半径之和仍能包住整圈播放中的所有转子。
        _minimum = Math.Min(0, Math.Min(_dc.X - xExtent, _dc.Y - yExtent));
        _maximum = Math.Max(1, Math.Max(_dc.X + xExtent, _dc.Y + yExtent));
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext drawing)
    {
        double width = RenderSize.Width;
        double height = RenderSize.Height;
        drawing.DrawRectangle(Background, null, new Rect(RenderSize));
        if (width < 230 || height < 220 || _maximum <= _minimum)
        {
            return;
        }

        const double inset = 8;
        const double gap = 6;
        double rowHeight = (height - 34 - gap) / 2;
        double plotHalfHeight = Math.Max(1, (rowHeight - 85) / 2);
        double plotWidth = width - 2 * inset - 52;
        double midpoint = _minimum + (_maximum - _minimum) / 2;
        double scale = Math.Min(plotWidth / (_maximum - _minimum), plotHalfHeight / Math.Max(_maxRadius, 0.01));
        DrawRow(drawing, new Rect(inset, inset, width - 2 * inset, rowHeight), false, midpoint, scale);
        DrawRow(drawing, new Rect(inset, inset + rowHeight + gap, width - 2 * inset, rowHeight), true, midpoint, scale);
        DrawLabel(drawing, ProjectionText.Get("Legend"), width / 2, height - 19, 11, Muted, TextAlignment.Center);
    }

    private void DrawRow(DrawingContext drawing, Rect row, bool isY, double midpoint, double scale)
    {
        int component = isY ? 1 : 0;
        Brush accent = isY ? YAccent : XAccent;
        Pen circle = isY ? YCircle : XCircle;
        Pen selected = isY ? YSelected : XSelected;
        Pen drop = isY ? YDrop : XDrop;
        double dc = isY ? _dc.Y : _dc.X;
        double total = isY ? _total.Y : _total.X;
        double axisY = row.Top + (row.Height - 9) / 2;
        double left = row.Left + 12;
        double right = row.Right - 12;
        double center = row.Left + row.Width / 2;
        double Map(double value) => center + (value - midpoint) * scale;
        Point OnAxis(double value) => new(Map(value), axisY);

        drawing.DrawRoundedRectangle(Card, null, row, 8, 8);
        DrawLabel(drawing, ProjectionText.Get(isY ? "YAxis" : "XAxis"), left, row.Top + 5, 13, accent);
        DrawLabel(drawing, ProjectionText.Format("Total", total), right, row.Top + 5, 13, TotalBrush, TextAlignment.Right);
        DrawLabel(drawing, ProjectionText.Get(isY ? "YFormula" : "XFormula"), left, row.Top + 23, 11, Muted);
        drawing.DrawLine(AxisPen, new Point(left, axisY), new Point(right, axisY));
        DrawArrowHead(drawing, AxisPen, new Point(right, axisY), 1);

        double tickY = row.Bottom - 45;
        double tickStep = GetTickStep((right - left - 30) / scale / 5);
        double firstTick = Math.Ceiling((midpoint + (left + 15 - center) / scale) / tickStep);
        double lastTick = Math.Floor((midpoint + (right - 15 - center) / scale) / tickStep);
        for (double tick = firstTick; tick <= lastTick; tick++)
        {
            double value = tick * tickStep;
            double x = Map(value);
            drawing.DrawLine(TickPen, new Point(x, axisY + 2), new Point(x, tickY));
            DrawLabel(drawing, value.ToString("G3", CultureInfo.CurrentCulture), x, tickY, 10, Muted, TextAlignment.Center);
        }

        for (int i = 0; i < _steps.Length / 2; i++)
        {
            if (i != _selectedIndex)
            {
                DrawStep(_steps[2 * i + component], circle, AxisPen, false);
            }
        }

        drawing.DrawEllipse(Card, DcPen, OnAxis(dc), 3.5, 3.5);
        if ((uint)_selectedIndex < (uint)(_steps.Length / 2))
        {
            ProjectionStep step = _steps[2 * _selectedIndex + component];
            DrawStep(step, selected, drop, true);
            string readout = step.Radius == 0
                ? ProjectionText.Format("ZeroSelection", _selectedIndex + 1, step.Sum)
                : ProjectionText.Format("Selection", _selectedIndex + 1, step.Real, step.Sum);
            string coefficients = ProjectionText.Format(isY ? "YCoefficients" : "XCoefficients", step.Cosine, step.Sine);
            DrawLabel(drawing, readout, left, row.Bottom - 25, 11, accent);
            DrawLabel(drawing, coefficients, right, row.Bottom - 25, 11, TextBrush, TextAlignment.Right);
        }

        Point endpoint = OnAxis(total);
        Point marker = new(endpoint.X, axisY - 9);
        drawing.DrawLine(TotalPen, endpoint, marker);
        drawing.PushTransform(new RotateTransform(45, marker.X, marker.Y));
        drawing.DrawRectangle(TotalBrush, null, new Rect(marker.X - 3, marker.Y - 3, 6, 6));
        drawing.Pop();

        void DrawStep(ProjectionStep step, Pen rotor, Pen projection, bool highlighted)
        {
            Point start = OnAxis(step.Start);
            if (step.Radius == 0)
            {
                if (highlighted)
                {
                    drawing.DrawEllipse(null, rotor, start, 5, 5);
                }

                return;
            }

            Point projected = OnAxis(step.Sum);
            // 虚部仅用于绘制转子，朝上为正；只有实部参与图像坐标的累加。
            Point tip = new(projected.X, axisY - step.Imaginary * scale);
            double radius = step.Radius * scale;
            drawing.DrawEllipse(null, rotor, start, radius, radius);
            drawing.DrawLine(rotor, start, tip);
            drawing.DrawLine(projection, tip, projected);
            drawing.DrawEllipse(rotor.Brush, null, projected, highlighted ? 3 : 1.5, highlighted ? 3 : 1.5);
            if (highlighted)
            {
                drawing.DrawLine(rotor, start, projected);
                if (Math.Abs(projected.X - start.X) >= 8)
                {
                    DrawArrowHead(drawing, rotor, projected, Math.Sign(step.Real));
                }
            }
        }
    }

    private static double GetTickStep(double target)
    {
        double power = Math.Pow(10, Math.Floor(Math.Log10(target)));
        double units = target / power;
        return power * (units <= 1 ? 1 : units <= 2 ? 2 : units <= 5 ? 5 : 10);
    }

    private static void DrawArrowHead(DrawingContext drawing, Pen pen, Point tip, int direction)
    {
        drawing.DrawLine(pen, tip, new Point(tip.X - 5 * direction, tip.Y - 3));
        drawing.DrawLine(pen, tip, new Point(tip.X - 5 * direction, tip.Y + 3));
    }

    private void DrawLabel(DrawingContext drawing, string text, double x, double y, double size, Brush brush,
        TextAlignment alignment = TextAlignment.Left)
    {
        var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, LabelTypeface,
            size, brush, VisualTreeHelper.GetDpi(this).PixelsPerDip);
        double offset = alignment == TextAlignment.Right ? label.Width : alignment == TextAlignment.Center ? label.Width / 2 : 0;
        drawing.DrawText(label, new Point(x - offset, y));
    }

    private static Brush MakeBrush(uint rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    private static Pen MakePen(Brush brush, double thickness, DashStyle? dash = null)
    {
        var pen = new Pen(brush, thickness);
        if (dash is not null)
        {
            pen.DashStyle = dash;
        }

        pen.Freeze();
        return pen;
    }
}
