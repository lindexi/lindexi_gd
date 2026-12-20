using System.Globalization;
using System.Resources;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace FourierProjections3D.Wpf;

internal sealed class AxisProjectionsView : FrameworkElement
{
    private static readonly Brush Card = MakeBrush(0x12233A);
    private static readonly Brush Muted = MakeBrush(0xB3C6DF);
    private static readonly Brush TotalBrush = MakeBrush(0xFCD888);
    private static readonly Pen AxisPen = MakePen(MakeBrush(0x66809E), 1);
    private static readonly Pen OffsetPen = MakePen(Muted, 1.2);
    private static readonly Pen TotalPen = MakePen(TotalBrush, 1.2);
    private static readonly AxisStyle[] Styles =
    [
        MakeStyle("X", 0x5EEAD4, 0x428782),
        MakeStyle("Y", 0xB9ABFF, 0x74669F),
        MakeStyle("Z", 0x7FCBFF, 0x4B7EA9)
    ];
    private static readonly Typeface Typeface = new("Segoe UI");
    private static readonly ResourceManager Text = new("FourierProjections3D.Wpf.AxisProjectionsViewStrings",
        typeof(AxisProjectionsView).Assembly);

    private readonly FourierAxisBasis[] _axes = new FourierAxisBasis[SpatialFourier.AxisCount];
    private FourierAxisStep[] _steps = [];
    private Point3D _total;
    private int _selectedIndex = -1;
    private int _plotExponent;
    private double _minimum;
    private double _maximum;
    private double _maxRadius;
    private bool _hasFrame;

    internal void Update(double[] coefficients, double radians, int selectedOrder)
    {
        int orderCount = SpatialFourier.GetOrderCount(coefficients);
        int stepCount = orderCount * SpatialFourier.AxisCount;
        if (_steps.Length != stepCount)
        {
            _steps = new FourierAxisStep[stepCount];
        }

        _total = SpatialFourier.Evaluate(coefficients, radians, _steps, _axes);
        _selectedIndex = selectedOrder > 0 && selectedOrder <= orderCount ? selectedOrder - 1 : -1;
        double largest = Math.Max(_axes[0].Magnitude, Math.Max(_axes[1].Magnitude, _axes[2].Magnitude));
        _plotExponent = largest == 0 ? 0 : Math.ILogB(largest);
        _minimum = _maximum = _maxRadius = 0;
        for (int axis = 0; axis < _axes.Length; axis++)
        {
            double extent = 0;
            for (int i = axis; i < _steps.Length; i += _axes.Length)
            {
                double radius = ToPlot(_steps[i].Radius, axis);
                extent += radius;
                _maxRadius = Math.Max(_maxRadius, radius);
            }

            // Every partial sum and the circles around it stay within offset ± sum of radii.
            double offset = ToPlot(_axes[axis].Offset, axis);
            _minimum = Math.Min(_minimum, offset - extent);
            _maximum = Math.Max(_maximum, offset + extent);
        }

        if (_minimum == _maximum)
        {
            _minimum = -1;
            _maximum = 1;
        }

        _hasFrame = true;
        InvalidateVisual();
    }

    private double ToPlot(double value, int axis) => Math.ScaleB(value, _axes[axis].Shift - _plotExponent);

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        const double gap = 4;
        double width = RenderSize.Width;
        double rowHeight = (RenderSize.Height - 2 * gap) / _axes.Length;
        if (!_hasFrame || width < 48 || rowHeight < 20)
        {
            return;
        }

        double midpoint = (_minimum + _maximum) / 2;
        double halfPlotHeight = Math.Max(0, (rowHeight - 54) / 2);
        double scale = (width - 40) / (_maximum - _minimum);
        if (_maxRadius > 0)
        {
            scale = Math.Min(scale, halfPlotHeight / _maxRadius);
        }

        double pixelsPerDip = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        for (int axis = 0; axis < _axes.Length; axis++)
        {
            DrawRow(drawingContext, new Rect(0, axis * (rowHeight + gap), width, rowHeight),
                axis, midpoint, scale, pixelsPerDip);
        }
    }

    private void DrawRow(DrawingContext drawing, Rect row, int axis, double midpoint, double scale, double pixelsPerDip)
    {
        AxisStyle style = Styles[axis];
        double left = row.Left + 8;
        double right = row.Right - 8;
        double axisY = row.Top + row.Height / 2;
        double center = row.Left + row.Width / 2;
        double Map(double value) => center + (ToPlot(value, axis) - midpoint) * scale;
        Point OnAxis(double value) => new(Map(value), axisY);

        drawing.DrawRoundedRectangle(Card, null, row, 6, 6);
        double headingWidth = Math.Min(54, (right - left) / 3);
        DrawLabel(drawing, row.Width >= 180 ? Format("AxisProjectionsView_Axis", style.Name) : style.Name,
            left, row.Top + 3, headingWidth, 12, style.Accent, pixelsPerDip);
        double total = axis == 0 ? _total.X : axis == 1 ? _total.Y : _total.Z;
        double totalLeft = left + headingWidth + 4;
        DrawLabel(drawing, Format("AxisProjectionsView_Total", FormatSigned(total)), totalLeft,
            row.Top + 3, right - totalLeft, 12, TotalBrush, pixelsPerDip,
            TextAlignment.Right);

        if (row.Height >= 54)
        {
            drawing.DrawLine(AxisPen, new Point(left, axisY), new Point(right, axisY));
            DrawArrow(drawing, AxisPen, new Point(right, axisY), 1);
            double zero = Map(0);
            drawing.DrawLine(AxisPen, new Point(zero, axisY - 3), new Point(zero, axisY + 3));

            for (int i = axis, order = 0; i < _steps.Length; i += _axes.Length, order++)
            {
                if (order != _selectedIndex)
                {
                    DrawStep(_steps[i], false);
                }
            }

            drawing.DrawEllipse(Card, OffsetPen, OnAxis(_axes[axis].Offset), 3, 3);
            double endpoint = _steps.Length == 0 ? _axes[axis].Offset : _steps[_steps.Length - _axes.Length + axis].End;
            Point marker = OnAxis(endpoint);
            drawing.DrawEllipse(TotalBrush, null, new Point(marker.X, marker.Y - 7), 3, 3);
            drawing.DrawLine(TotalPen, new Point(marker.X, marker.Y - 5), marker);
        }

        if (row.Height >= 36)
        {
            string contribution = GetText("AxisProjectionsView_NoSelection");
            Brush brush = Muted;
            if (_selectedIndex >= 0)
            {
                FourierAxisStep step = _steps[_selectedIndex * _axes.Length + axis];
                if (row.Height >= 54)
                {
                    DrawStep(step, true);
                }

                contribution = Format("AxisProjectionsView_Contribution", _selectedIndex + 1,
                    FormatSigned(Math.ScaleB(step.Real, _axes[axis].Shift)));
                brush = style.Accent;
            }

            DrawLabel(drawing, contribution, left, row.Bottom - 17, right - left, 11, brush, pixelsPerDip);
        }

        void DrawStep(FourierAxisStep step, bool selected)
        {
            double radius = ToPlot(step.Radius, axis) * scale;
            Point start = OnAxis(step.Start);
            if (radius < 0.5)
            {
                if (selected)
                {
                    drawing.DrawEllipse(null, style.Selected, start, 4, 4);
                }

                return;
            }

            Pen rotor = selected ? style.Selected : style.Rotor;
            Point projection = OnAxis(step.End);
            Point tip = new(projection.X, axisY - ToPlot(step.Imaginary, axis) * scale);
            drawing.DrawEllipse(null, rotor, start, radius, radius);
            drawing.DrawLine(rotor, start, tip);
            drawing.DrawLine(selected ? style.Drop : rotor, tip, projection);
            if (selected)
            {
                drawing.DrawLine(style.Selected, start, projection);
                if (Math.Abs(projection.X - start.X) >= 7)
                {
                    DrawArrow(drawing, style.Selected, projection, Math.Sign(step.Real));
                }

                drawing.DrawEllipse(style.Accent, null, tip, 2.5, 2.5);
            }
        }
    }

    private static void DrawArrow(DrawingContext drawing, Pen pen, Point tip, int direction)
    {
        drawing.DrawLine(pen, new Point(tip.X - 4 * direction, tip.Y - 2.5), tip);
        drawing.DrawLine(pen, new Point(tip.X - 4 * direction, tip.Y + 2.5), tip);
    }

    private static void DrawLabel(DrawingContext drawing, string text, double x, double y, double width, double size,
        Brush brush, double pixelsPerDip, TextAlignment alignment = TextAlignment.Left)
    {
        var label = new FormattedText(text, CultureInfo.CurrentCulture, FlowDirection.LeftToRight, Typeface, size,
            brush, pixelsPerDip)
        {
            MaxTextWidth = width,
            MaxLineCount = 1,
            Trimming = TextTrimming.CharacterEllipsis,
            TextAlignment = alignment
        };
        drawing.DrawText(label, new Point(x, y));
    }

    private static string FormatSigned(double value)
    {
        CultureInfo culture = CultureInfo.CurrentCulture;
        if (!double.IsFinite(value))
        {
            NumberFormatInfo signs = culture.NumberFormat;
            return value < 0 ? signs.NegativeSign + "∞" : signs.PositiveSign + "∞";
        }

        double magnitude = Math.Abs(value);
        string format = magnitude is > 0 and < 0.001 or >= 10_000
            ? "+0.###E+0;-0.###E+0;0"
            : "+0.######;-0.######;0";
        return value.ToString(format, culture);
    }

    private static string GetText(string name) => Text.GetString(name, CultureInfo.CurrentUICulture) ?? name;

    private static string Format(string name, object value) => string.Format(CultureInfo.CurrentCulture, GetText(name), value);

    private static string Format(string name, object first, object second) =>
        string.Format(CultureInfo.CurrentCulture, GetText(name), first, second);

    private static AxisStyle MakeStyle(string name, int accentColor, int rotorColor)
    {
        Brush accent = MakeBrush(accentColor);
        return new AxisStyle(name, accent, MakePen(MakeBrush(rotorColor), 1), MakePen(accent, 1.7),
            MakePen(accent, 1.1, DashStyles.Dash));
    }

    private static Brush MakeBrush(int rgb)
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

    private sealed record AxisStyle(string Name, Brush Accent, Pen Rotor, Pen Selected, Pen Drop);
}
