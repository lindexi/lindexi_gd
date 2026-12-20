using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using System.Windows.Threading;
using FourierProjections3D.Wpf;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using SpatialWindow = FourierProjections3D.Wpf.MainWindow;

namespace FourierContour.Tests;

[TestClass]
public sealed class SpatialProjectionTests
{
    private const double Tolerance = 1e-10;
    private const double Diagonal = 0.7071067811865476;

    // The first cosine, first sine and second cosine vectors span 3D (determinant 3152).
    private readonly double[] _coefficients =
    [
        1, -2, 3,
        2, -3, 5, 7, -11, 13,
        17, 19, -23, 29, 31, -37
    ];

    [TestMethod]
    [DataRow(0.0, 20.0, -20.0, 23.0)]
    [DataRow(Math.PI / 4, 20 - Diagonal, 27 + 12 * Diagonal, -34 + 2 * Diagonal)]
    [DataRow(Math.PI / 2, -19.0, 28.0, -15.0)]
    [DataRow(Math.PI, 16.0, -30.0, 45.0)]
    [DataRow(3 * Math.PI / 2, -13.0, 14.0, -41.0)]
    public void EvaluateReturnsKnownPointsOnTheNonPlanarCurve(double radians, double x, double y, double z)
    {
        var actual = SpatialFourier.Evaluate(_coefficients, radians);

        AssertPointNear(new Point3D(x, y, z), actual);
    }

    [TestMethod]
    [DataRow(0.0)]
    [DataRow(0.73)]
    [DataRow(-1.17)]
    public void EvaluateRepeatsAfterOneFullTurn(double radians)
    {
        var expected = SpatialFourier.Evaluate(_coefficients, radians);
        var nextTurn = SpatialFourier.Evaluate(_coefficients, radians + Math.Tau);

        AssertPointNear(expected, nextTurn);
    }

    [STATestMethod]
    public void SingleStepsMoveThePointAndGrowViewportGeometryUntilReset() => WithWindow(window =>
    {
        var viewport = FindViewport(window);
        int initialTriangles = CountTriangles(viewport);
        Point3D start = window.PreviewPosition;

        Click(window, "StepButton");
        Assert.AreEqual(1, window.CurrentStep);
        Assert.AreNotEqual(start, window.PreviewPosition);
        AssertViewportContainsPreviewPoint(viewport, window.PreviewPosition);
        int firstTriangles = CountTriangles(viewport);
        Assert.IsTrue(firstTriangles > initialTriangles, "The first step did not add viewport triangles.");

        Point3D firstPosition = window.PreviewPosition;
        Click(window, "StepButton");
        Assert.AreEqual(2, window.CurrentStep);
        Assert.AreNotEqual(firstPosition, window.PreviewPosition);
        AssertViewportContainsPreviewPoint(viewport, window.PreviewPosition);
        Assert.IsTrue(CountTriangles(viewport) > firstTriangles, "The second step did not extend the 3D trace.");

        Click(window, "ResetButton");
        Assert.AreEqual((0, start, initialTriangles), (window.CurrentStep, window.PreviewPosition, CountTriangles(viewport)));
    });

    [STATestMethod]
    public void PlaybackAdvancesThroughDispatcherTicksAndSingleStepStopsIt() => WithWindow(window =>
    {
        Point3D start = window.PreviewPosition;
        Click(window, "PlayButton");
        PumpUntil(() => window.CurrentStep >= 2, TimeSpan.FromSeconds(5));
        Assert.IsTrue(window.CurrentStep >= 2, "Playback did not advance through dispatcher ticks.");
        Assert.AreNotEqual(start, window.PreviewPosition);
        int playingStep = window.CurrentStep;

        Click(window, "StepButton");
        var stepped = (window.CurrentStep, window.PreviewPosition);
        Assert.AreEqual(playingStep + 1, stepped.CurrentStep);
        PumpUntil(() => window.CurrentStep != stepped.CurrentStep, TimeSpan.FromMilliseconds(200));

        Assert.AreEqual(stepped, (window.CurrentStep, window.PreviewPosition));
    });

    [STATestMethod]
    public void ResetWhilePlayingRestoresAndHoldsTheStart() => WithWindow(window =>
    {
        Point3D start = window.PreviewPosition;
        Click(window, "PlayButton");
        PumpUntil(() => window.CurrentStep >= 2, TimeSpan.FromSeconds(5));
        Assert.IsTrue(window.CurrentStep >= 2, "Playback did not reach a frame to reset.");

        Click(window, "ResetButton");
        Assert.AreEqual((0, start), (window.CurrentStep, window.PreviewPosition));
        PumpUntil(() => window.CurrentStep != 0, TimeSpan.FromMilliseconds(200));

        Assert.AreEqual((0, start), (window.CurrentStep, window.PreviewPosition));
    });

    [STATestMethod]
    [DataRow("RotationX", 1.0, 0.0, 0.0, 35.0)]
    [DataRow("RotationY", 0.0, 1.0, 0.0, -40.0)]
    [DataRow("RotationZ", 0.0, 0.0, 1.0, 55.0)]
    public void RotationSliderChangesTheViewAroundItsOwnAxisWithoutChangingTheFrame(
        string sliderName, double x, double y, double z, double degrees) => WithWindow(window =>
    {
        Click(window, "StepButton");
        Assert.AreEqual(1, window.CurrentStep);
        var frame = (window.CurrentStep, window.PreviewPosition);
        var viewport = FindViewport(window);
        var camera = (ProjectionCamera)viewport.Camera;
        var lookBefore = camera.LookDirection;
        var upBefore = camera.UpDirection;
        var rotation = new RotateTransform3D(new AxisAngleRotation3D(new Vector3D(x, y, z), degrees));

        var slider = Find<Slider>(window, sliderName);
        slider.SetCurrentValue(Slider.ValueProperty, slider.Value + degrees);
        window.UpdateLayout();
        var rotatedCamera = (ProjectionCamera)viewport.Camera;

        Assert.IsTrue((rotatedCamera.LookDirection - lookBefore).Length > Tolerance, $"{sliderName} did not rotate the view.");
        Assert.AreEqual(0.0, (rotation.Transform(lookBefore) - rotatedCamera.LookDirection).Length, Tolerance, "Camera look direction");
        Assert.AreEqual(0.0, (rotation.Transform(upBefore) - rotatedCamera.UpDirection).Length, Tolerance, "Camera up direction");
        Assert.AreEqual(frame, (window.CurrentStep, window.PreviewPosition));
    });

    private static void AssertPointNear(Point3D expected, Point3D actual)
    {
        Assert.AreEqual(expected.X, actual.X, Tolerance, "X");
        Assert.AreEqual(expected.Y, actual.Y, Tolerance, "Y");
        Assert.AreEqual(expected.Z, actual.Z, Tolerance, "Z");
    }

    private static void AssertViewportContainsPreviewPoint(Viewport3D viewport, Point3D preview)
    {
        var direction = (Vector3D)preview;
        direction.Normalize();

        // The viewport uniformly fits model coordinates; compare the direction of a marker's center, not its scale.
        Assert.IsTrue(ViewportMeshes(viewport).Any(item =>
        {
            var bounds = item.Mesh.Bounds;
            var center = (Vector3D)item.ToScene.Transform(new Point3D(
                bounds.X + bounds.SizeX / 2, bounds.Y + bounds.SizeY / 2, bounds.Z + bounds.SizeZ / 2));
            center.Normalize();
            return (center - direction).Length < Tolerance;
        }), $"No triangulated viewport geometry is centered on the ray through preview point {preview}.");
    }

    private static int CountTriangles(Viewport3D viewport) =>
        ViewportMeshes(viewport).Sum(item => item.Mesh.TriangleIndices.Count / 3);

    private static IEnumerable<(MeshGeometry3D Mesh, Matrix3D ToScene)> ViewportMeshes(Viewport3D viewport) =>
        viewport.Children.OfType<ModelVisual3D>().SelectMany(visual => VisualMeshes(visual, Matrix3D.Identity));

    private static IEnumerable<(MeshGeometry3D Mesh, Matrix3D ToScene)> VisualMeshes(ModelVisual3D visual, Matrix3D parent)
    {
        Matrix3D toScene = visual.Transform.Value * parent;
        return ModelMeshes(visual.Content, toScene)
            .Concat(visual.Children.OfType<ModelVisual3D>().SelectMany(child => VisualMeshes(child, toScene)));
    }

    private static IEnumerable<(MeshGeometry3D Mesh, Matrix3D ToScene)> ModelMeshes(Model3D? model, Matrix3D parent)
    {
        return model switch
        {
            Model3DGroup group => group.Children.SelectMany(child => ModelMeshes(child, group.Transform.Value * parent)),
            GeometryModel3D { Geometry: MeshGeometry3D mesh } geometry when mesh.TriangleIndices.Count >= 3 =>
                new[] { (mesh, geometry.Transform.Value * parent) },
            _ => []
        };
    }

    private static Viewport3D FindViewport(SpatialWindow window)
    {
        var viewports = Descendants(window).OfType<Viewport3D>().ToArray();
        Assert.AreEqual(1, viewports.Length, "Expected one WPF 3D viewport in the window's visual tree.");
        var viewport = viewports[0];
        Assert.IsInstanceOfType<ProjectionCamera>(viewport.Camera);
        return viewport;
    }

    private static IEnumerable<DependencyObject> Descendants(DependencyObject root)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(root); i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            yield return child;
            foreach (var descendant in Descendants(child))
            {
                yield return descendant;
            }
        }
    }

    private static T Find<T>(SpatialWindow window, string name) where T : FrameworkElement
    {
        var control = window.FindName(name);
        Assert.IsInstanceOfType<T>(control, name);
        return (T)control;
    }

    private static void Click(SpatialWindow window, string name)
    {
        var button = Find<Button>(window, name);
        Assert.IsTrue(button.IsEnabled, $"{name} is disabled.");
        button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
    }

    private static void WithWindow(Action<SpatialWindow> test)
    {
        var window = new SpatialWindow
        {
            ShowActivated = false,
            ShowInTaskbar = false,
            WindowStartupLocation = WindowStartupLocation.Manual,
            Left = -10000,
            Top = -10000
        };
        try
        {
            window.Show();
            window.UpdateLayout();
            test(window);
        }
        finally
        {
            window.Close();
        }
    }

    private static void PumpUntil(Func<bool> condition, TimeSpan timeout)
    {
        var stopwatch = Stopwatch.StartNew();
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(10) };
        timer.Tick += (_, _) => frame.Continue = !condition() && stopwatch.Elapsed < timeout;
        timer.Start();
        try
        {
            Dispatcher.PushFrame(frame);
        }
        finally
        {
            timer.Stop();
        }
    }
}
