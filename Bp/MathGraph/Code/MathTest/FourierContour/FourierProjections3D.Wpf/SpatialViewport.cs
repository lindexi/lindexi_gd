using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace FourierProjections3D.Wpf;

internal sealed class SpatialViewport : Grid
{
    private const double TraceRadius = 0.012;
    private const double CameraDistance = 10;
    private static readonly Vector3D[] Axes = [new(1, 0, 0), new(0, 1, 0), new(0, 0, 1)];
    private static readonly string[] AxisNames = ["X", "Y", "Z"];
    private static readonly string[] PlaneNames = ["YZ", "XZ", "XY"];
    private static readonly Brush[] AxisBrushes = [CreateBrush(0x5EEAD4), CreateBrush(0xB9ABFF), CreateBrush(0x7FCBFF)];
    private static readonly Brush TraceBrush = CreateBrush(0xEDF5FF);
    private static readonly Brush CurrentBrush = CreateBrush(0xFCD888);
    private static readonly Material TraceMaterial = CreateMaterial(TraceBrush);
    private static readonly Material CurrentMaterial = CreateMaterial(CurrentBrush);

    private readonly Grid _stage = new() { ClipToBounds = true };
    private readonly Canvas _labels = new() { IsHitTestVisible = false };
    private readonly OrthographicCamera _camera = new() { NearPlaneDistance = 0.1, FarPlaneDistance = 20, Width = 4 };
    private readonly Model3DGroup _axes = new();
    private readonly Model3DGroup _trace = new();
    private readonly GeometryModel3D[] _guides = new GeometryModel3D[3];
    private readonly GeometryModel3D[] _projections = new GeometryModel3D[3];
    private readonly GeometryModel3D _current = CreateMarker(CurrentMaterial);
    private readonly TextBlock[] _axisLabels = new TextBlock[3];
    private readonly Point3D[] _labelPositions = new Point3D[3];

    private Point3D[] _samples = [];
    private GeometryModel3D?[] _segments = [];
    private int _step = -1;
    private Point3D _center;
    private double _fitDiameter;
    private Vector3D _viewOffset;
    private Vector3D _viewUp;

    internal SpatialViewport()
    {
        ClipToBounds = true;
        RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
        RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var scene = new Model3DGroup();
        scene.Children.Add(new AmbientLight(Color.FromRgb(170, 170, 170)));
        scene.Children.Add(new DirectionalLight(Color.FromRgb(180, 180, 180), new Vector3D(-2, -3, -4)));
        scene.Children.Add(_axes);
        scene.Children.Add(_trace);
        scene.Children.Add(_current);

        var viewport = new Viewport3D { Camera = _camera, IsHitTestVisible = false };
        viewport.Children.Add(new ModelVisual3D { Content = scene });
        _stage.Children.Add(viewport);
        _stage.Children.Add(_labels);
        Children.Add(_stage);

        var legend = new WrapPanel { IsHitTestVisible = false, Margin = new Thickness(0, 4, 0, 0) };
        for (int i = 0; i < Axes.Length; i++)
        {
            var material = CreateMaterial(AxisBrushes[i]);
            _guides[i] = new GeometryModel3D { Material = material, Transform = new MatrixTransform3D() };
            _projections[i] = CreateMarker(material);
            scene.Children.Add(_guides[i]);
            scene.Children.Add(_projections[i]);

            _axisLabels[i] = new TextBlock
            {
                Text = $"+{AxisNames[i]}", Foreground = AxisBrushes[i], FontWeight = FontWeights.Bold,
                Background = CreateBrush(0x142239), Padding = new Thickness(2, 0, 2, 0)
            };
            _labels.Children.Add(_axisLabels[i]);
            AddLegend(legend, $"{AxisNames[i]} 轴 / {PlaneNames[i]} 面", AxisBrushes[i]);
        }

        AddLegend(legend, "轨迹", TraceBrush);
        AddLegend(legend, "当前点", CurrentBrush);
        SetRow(legend, 1);
        Children.Add(legend);

        SetRotation(0, 0, 0);
        _stage.SizeChanged += (_, _) => UpdateFraming();
        SetCurve([]);
    }

    internal void SetCurve(IReadOnlyList<Point3D> samples)
    {
        ArgumentNullException.ThrowIfNull(samples);

        // Normalize before subtracting coordinates so large finite offsets cannot overflow the fit.
        var points = new Point3D[samples.Count];
        double scale = 0;
        for (int i = 0; i < points.Length; i++)
        {
            var point = samples[i];
            if (!double.IsFinite(point.X) || !double.IsFinite(point.Y) || !double.IsFinite(point.Z))
            {
                // An overflowed sample is a gap, not renderable geometry.
                points[i] = new Point3D(double.NaN, 0, 0);
                continue;
            }

            points[i] = point;
            scale = Math.Max(scale, Math.Max(Math.Abs(point.X), Math.Max(Math.Abs(point.Y), Math.Abs(point.Z))));
        }

        if (scale == 0)
        {
            scale = 1;
        }

        var minimum = new Point3D();
        var maximum = new Point3D();
        for (int i = 0; i < points.Length; i++)
        {
            var point = points[i];
            if (!double.IsFinite(point.X))
            {
                continue;
            }

            point = new Point3D(point.X / scale, point.Y / scale, point.Z / scale);
            points[i] = point;
            minimum = new Point3D(Math.Min(minimum.X, point.X), Math.Min(minimum.Y, point.Y), Math.Min(minimum.Z, point.Z));
            maximum = new Point3D(Math.Max(maximum.X, point.X), Math.Max(maximum.Y, point.Y), Math.Max(maximum.Z, point.Z));
        }

        _samples = points;
        _segments = new GeometryModel3D?[Math.Max(0, points.Length - 1)];
        _trace.Children.Clear();
        _step = -1;
        RebuildAxes(minimum, maximum);
        SetStep(0);
    }

    internal void SetStep(int step)
    {
        if (_samples.Length == 0)
        {
            _current.Geometry = null;
            for (int i = 0; i < Axes.Length; i++)
            {
                _guides[i].Geometry = null;
                _projections[i].Geometry = null;
            }

            return;
        }

        step = Math.Clamp(step, 0, _samples.Length - 1);
        if (step == _step)
        {
            return;
        }

        // Each segment owns a transform and shares the frozen unit mesh. Rewind only removes the tail.
        for (int i = _step - 1; i >= step; i--)
        {
            if (_segments[i] is not null)
            {
                _trace.Children.RemoveAt(_trace.Children.Count - 1);
            }
        }

        for (int i = Math.Max(0, _step); i < step; i++)
        {
            var segment = _segments[i] ??= CreateSegment(_samples[i], _samples[i + 1]);
            if (segment is not null)
            {
                _trace.Children.Add(segment);
            }
        }

        _step = step;
        UpdateCurrentPoint(_samples[step]);
    }

    internal void SetRotation(double xDegrees, double yDegrees, double zDegrees)
    {
        if (!double.IsFinite(xDegrees) || !double.IsFinite(yDegrees) || !double.IsFinite(zDegrees))
        {
            return;
        }

        var rotation = Matrix3D.Identity;
        rotation.Rotate(new Quaternion(Axes[0], xDegrees % 360));
        rotation.Rotate(new Quaternion(Axes[1], yDegrees % 360));
        rotation.Rotate(new Quaternion(Axes[2], zDegrees % 360));
        var offset = new Vector3D(3, 2.25, 4.5);
        offset.Normalize();
        _viewOffset = rotation.Transform(offset * CameraDistance);
        _viewUp = rotation.Transform(Axes[1]);
        UpdateCamera();
        PositionAxisLabels();
    }

    private void RebuildAxes(Point3D minimum, Point3D maximum)
    {
        var lower = new[] { minimum.X, minimum.Y, minimum.Z };
        var upper = new[] { maximum.X, maximum.Y, maximum.Z };
        var halfExtents = new double[Axes.Length];
        var center = new double[Axes.Length];
        _axes.Children.Clear();
        for (int i = 0; i < Axes.Length; i++)
        {
            double start = Math.Min(-0.35, lower[i] - 0.12);
            double end = Math.Max(0.35, upper[i] + 0.12);
            var direction = Axes[i];
            var material = CreateMaterial(AxisBrushes[i]);
            var shaftEnd = (Point3D)(direction * (end - 0.075));
            _axes.Children.Add(CreateShaft(SpatialMesh.Tube, material, (Point3D)(direction * start), shaftEnd, 0.008));
            _axes.Children.Add(CreateShaft(SpatialMesh.Cone, material, shaftEnd, (Point3D)(direction * end), 0.032));
            _labelPositions[i] = (Point3D)(direction * (end + 0.06));

            center[i] = (start + end + 0.06) / 2;
            halfExtents[i] = (end + 0.06 - start) / 2;
        }

        // The bounding sphere fits the full curve, axes and plane projections at every rotation.
        _center = new Point3D(center[0], center[1], center[2]);
        _fitDiameter = 2.16 * new Vector3D(halfExtents[0], halfExtents[1], halfExtents[2]).Length + 0.1;
        UpdateCamera();
        UpdateFraming();
    }

    private void UpdateCurrentPoint(Point3D point)
    {
        bool visible = double.IsFinite(point.X);
        SetMarker(_current, point, 0.04, visible);
        for (int i = 0; i < Axes.Length; i++)
        {
            var projection = i switch
            {
                0 => new Point3D(0, point.Y, point.Z),
                1 => new Point3D(point.X, 0, point.Z),
                _ => new Point3D(point.X, point.Y, 0)
            };
            var direction = projection - point;
            bool showGuide = visible && direction.LengthSquared > 1e-12;
            _guides[i].Geometry = showGuide ? SpatialMesh.Tube : null;
            if (showGuide)
            {
                ((MatrixTransform3D)_guides[i].Transform).Matrix = SpatialMesh.Along(point, direction, 0.005);
            }

            SetMarker(_projections[i], projection, 0.024, showGuide);
        }
    }

    private void UpdateCamera()
    {
        _camera.Position = _center + _viewOffset;
        _camera.LookDirection = -_viewOffset;
        _camera.UpDirection = _viewUp;
    }

    private void UpdateFraming()
    {
        double width = _stage.ActualWidth;
        double height = _stage.ActualHeight;
        if (width > 1 && height > 1 && double.IsFinite(width) && double.IsFinite(height))
        {
            _camera.Width = _fitDiameter * (width / Math.Min(width, height));
        }

        PositionAxisLabels();
    }

    private void PositionAxisLabels()
    {
        double width = _stage.ActualWidth;
        double height = _stage.ActualHeight;
        if (width < 48 || height < 48 || !double.IsFinite(width) || !double.IsFinite(height))
        {
            _labels.Visibility = Visibility.Hidden;
            return;
        }

        _labels.Visibility = Visibility.Visible;
        var right = Vector3D.CrossProduct(_camera.LookDirection, _camera.UpDirection);
        right.Normalize();
        var up = Vector3D.CrossProduct(right, _camera.LookDirection);
        up.Normalize();
        double pixelsPerUnit = width / _camera.Width;
        for (int i = 0; i < Axes.Length; i++)
        {
            var label = _axisLabels[i];
            label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
            var size = label.DesiredSize;
            var relative = _labelPositions[i] - _center;
            double x = width / 2 + Vector3D.DotProduct(relative, right) * pixelsPerUnit;
            double y = height / 2 - Vector3D.DotProduct(relative, up) * pixelsPerUnit;
            Canvas.SetLeft(label, Math.Clamp(x - size.Width / 2, 0, Math.Max(0, width - size.Width)));
            Canvas.SetTop(label, Math.Clamp(y - size.Height / 2, 0, Math.Max(0, height - size.Height)));
        }
    }

    private static GeometryModel3D? CreateSegment(Point3D start, Point3D end)
    {
        var direction = end - start;
        if (!double.IsFinite(direction.X) || direction.LengthSquared <= 1e-12)
        {
            return null;
        }

        // Slightly overlap neighboring cylinders so joints do not show cracks at sharp turns.
        double length = direction.Length;
        var overlap = direction * (Math.Min(TraceRadius * 0.5, length * 0.25) / length);
        return CreateShaft(SpatialMesh.Tube, TraceMaterial, start - overlap, end, TraceRadius);
    }

    private static GeometryModel3D CreateShaft(MeshGeometry3D geometry, Material material, Point3D start, Point3D end, double radius)
    {
        var model = new GeometryModel3D(geometry, material)
        {
            Transform = new MatrixTransform3D(SpatialMesh.Along(start, end - start, radius))
        };
        model.Freeze();
        return model;
    }

    private static GeometryModel3D CreateMarker(Material material) => new()
    {
        Material = material, Transform = new MatrixTransform3D()
    };

    private static void SetMarker(GeometryModel3D model, Point3D point, double radius, bool visible)
    {
        model.Geometry = visible ? SpatialMesh.Sphere : null;
        if (visible)
        {
            ((MatrixTransform3D)model.Transform).Matrix = SpatialMesh.At(point, radius);
        }
    }

    private static void AddLegend(Panel legend, string text, Brush brush) => legend.Children.Add(new TextBlock
    {
        Text = text, Foreground = brush, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, 0, 10, 2)
    });

    private static Brush CreateBrush(int rgb)
    {
        var brush = new SolidColorBrush(Color.FromRgb((byte)(rgb >> 16), (byte)(rgb >> 8), (byte)rgb));
        brush.Freeze();
        return brush;
    }

    private static Material CreateMaterial(Brush brush)
    {
        var material = new DiffuseMaterial(brush);
        material.Freeze();
        return material;
    }
}
