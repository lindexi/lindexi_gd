using System.Globalization;
using System.IO;
using System.Resources;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;

namespace FourierContour.Wpf;

public partial class MainWindow : Window
{
    private const int PointCount = 512;
    private static readonly ResourceManager Strings = new("FourierContour.Wpf.Strings", typeof(MainWindow).Assembly);
    private string? _imagePath;
    private string? _modelPath;

    /// <summary>初始化独立的轮廓预测窗口。</summary>
    public MainWindow()
    {
        InitializeComponent();
        StatusText.Text = Text("GettingStarted");
    }

    private async void SelectImage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = Text("SelectImage"), Filter = Text("ImageFilter") };
        if (dialog.ShowDialog(this) == true)
        {
            _imagePath = ImagePathText.Text = dialog.FileName;
            await RefreshAsync();
        }
    }

    private async void SelectModel_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = Text("SelectModel"), Filter = Text("ModelFilter") };
        if (dialog.ShowDialog(this) == true)
        {
            _modelPath = ModelPathText.Text = dialog.FileName;
            await RefreshAsync();
        }
    }

    private async void Predict_Click(object sender, RoutedEventArgs e) => await RefreshAsync();

    private async Task RefreshAsync()
    {
        string? imagePath = _imagePath;
        string? modelPath = _modelPath;
        PredictedContour.Data = null;
        CoefficientsGrid.ItemsSource = null;
        FormulaText.Clear();
        if (imagePath is null)
        {
            StatusText.Text = Text("ImageRequired");
            return;
        }

        FileControls.IsEnabled = false;
        OriginalImage.Source = null;
        ImageSurface.Width = ImageSurface.Height = 0;
        string errorMessage = "ImageError";
        try
        {
            StatusText.Text = Text("ReadingImage");
            var bitmap = await Task.Run(() => LoadPreview(imagePath));
            ImageSurface.Width = bitmap.PixelWidth;
            ImageSurface.Height = bitmap.PixelHeight;
            OriginalImage.Source = bitmap;

            if (modelPath is null)
            {
                StatusText.Text = Text("ModelRequired");
                return;
            }

            errorMessage = "ModelError";
            StatusText.Text = Text("LoadingModel");
            ContourModel model;
            try
            {
                model = await Task.Run(() => ContourModel.Load(modelPath));
            }
            catch (IOException ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
            {
                StatusText.Text = Text("ModelNotFound");
                return;
            }

            errorMessage = "PredictionError";
            StatusText.Text = Text("Predicting");
            var result = await Task.Run(() => Predict(imagePath, model, bitmap.PixelWidth, bitmap.PixelHeight));
            PredictedContour.StrokeThickness = Math.Max(bitmap.PixelWidth, bitmap.PixelHeight) / 180.0;
            PredictedContour.Data = result.Geometry;
            CoefficientsGrid.ItemsSource = result.Coefficients;
            FormulaText.Text = result.Formula;
            StatusText.Text = Text("Completed");
        }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException or FormatException or
                                   NotSupportedException or COMException or ArgumentException or InvalidOperationException or OverflowException)
        {
            StatusText.Text = string.Format(CultureInfo.CurrentCulture, Text(errorMessage), ex.Message);
        }
        finally
        {
            PredictButton.IsEnabled = modelPath is not null;
            FileControls.IsEnabled = true;
        }
    }

    private static BitmapSource LoadPreview(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var bitmap = decoder.Frames[0];
        bitmap.Freeze();
        return bitmap;
    }

    private static Prediction Predict(string imagePath, ContourModel model, int width, int height)
    {
        float[] coefficients = model.Predict(ContourData.ReadImage(imagePath));
        var points = ContourData.Decode(coefficients, PointCount);
        var vertices = new Point[points.Length - 1];
        for (int i = 1; i < points.Length; i++)
        {
            vertices[i - 1] = new Point(points[i].X * width, points[i].Y * height);
        }

        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(new Point(points[0].X * width, points[0].Y * height), isFilled: false, isClosed: true);
            context.PolyLineTo(vertices, isStroked: true, isSmoothJoin: true);
        }
        geometry.Freeze();

        var rows = new CoefficientRow[coefficients.Length];
        rows[0] = CreateRow("x0", 0);
        rows[1] = CreateRow("y0", 1);
        for (int i = 2; i < rows.Length; i++)
        {
            int term = i - 2;
            char prefix = "abcd"[term % 4];
            rows[i] = CreateRow(string.Create(CultureInfo.InvariantCulture, $"{prefix}{term / 4 + 1}"), i);
        }

        return new Prediction(geometry, rows, ContourData.FormatFormula(coefficients));

        CoefficientRow CreateRow(string name, int index) => new(name, coefficients[index].ToString("G9", CultureInfo.InvariantCulture));
    }

    private static string Text(string key) => Strings.GetString(key) ?? throw new MissingManifestResourceException(key);

    private sealed record Prediction(StreamGeometry Geometry, CoefficientRow[] Coefficients, string Formula);
    private sealed record CoefficientRow(string Name, string Value);
}
