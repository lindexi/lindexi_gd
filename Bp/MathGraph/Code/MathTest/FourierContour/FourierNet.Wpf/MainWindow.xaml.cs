using System.Collections.ObjectModel;
using System.Globalization;
using System.IO;
using System.Resources;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Microsoft.Win32;

namespace FourierContour.Wpf;

public partial class MainWindow : Window
{
    private const int PointCount = 512;
    private const int MinSupportedInputSide = 32;
    private const int MaxSupportedInputSide = 1024;
    private static readonly ResourceManager Strings = new("FourierContour.Wpf.Strings", typeof(MainWindow).Assembly);
    private readonly string _assetsDirectory = Path.Combine(AppContext.BaseDirectory, "Assets");
    private readonly ObservableCollection<TrainingRun> _runs = [];
    private readonly ConditionalWeakTable<BitmapSource, Task<ReferenceResult>> _referenceContours = new();
    private readonly string _modelOutputDirectory;
    private string _trainingDirectory;
    private string? _validationDirectory;
    private string? _imagePath;
    private float[]? _displayedCoefficients;
    private string? _manualImagePath;
    private string? _modelPath;
    private CancellationTokenSource? _training;
    private TrainingRun? _activeRun;
    private float _liveLearningRate;
    private bool _closed;
    private bool _followLatest;
    private bool _selectingFrame;
    private bool _predicting;

    /// <summary>初始化训练工作台，并预选随应用分发的 Assets 目录。</summary>
    public MainWindow()
        : this(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "FourierNet", "Models"))
    {
    }

    /// <summary>初始化训练工作台，并指定训练模型的输出目录。</summary>
    public MainWindow(string modelOutputDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelOutputDirectory);
        _modelOutputDirectory = Path.GetFullPath(modelOutputDirectory);
        _trainingDirectory = _assetsDirectory;
        InitializeComponent();
        var defaults = new TrainingSettings();
        EpochsInput.Text = defaults.Epochs.ToString(CultureInfo.CurrentCulture);
        SeedInput.Text = defaults.Seed.ToString(CultureInfo.CurrentCulture);
        BatchInput.Text = defaults.BatchSize.ToString(CultureInfo.CurrentCulture);
        RateInput.Text = defaults.LearningRate.ToString(CultureInfo.CurrentCulture);
        MaxInputSideInput.Text = defaults.MaxInputSide.ToString(CultureInfo.CurrentCulture);
        RunSelector.ItemsSource = _runs;
        SetTrainingDirectory(_assetsDirectory);
        SetValidationDirectory(defaults.ValidationDirectory);
        UpdateRunSummary(null);
        ShowMetrics(null, null, null);
        UpdateControls();
        StatusText.Text = Text("GettingStarted");
        Closed += (_, _) =>
        {
            _closed = true;
            _training?.Cancel();
            _galleryRequest?.Cancel();
            InvalidatePreview();
        };
    }

    private void SelectFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Text("SelectTrainingFolder") };
        if (Directory.Exists(_trainingDirectory))
        {
            dialog.InitialDirectory = _trainingDirectory;
        }
        if (dialog.ShowDialog(this) == true)
        {
            SetTrainingDirectory(dialog.FolderName);
        }
    }

    private void UseAssets_Click(object sender, RoutedEventArgs e) => SetTrainingDirectory(_assetsDirectory);

    private void SetTrainingDirectory(string directory)
    {
        _trainingDirectory = directory;
        DirectoryText.Text = directory == _assetsDirectory ? Text("DefaultAssets") : directory;
        DirectoryText.ToolTip = directory;
        if (RunSelector.SelectedItem is null)
        {
            RefreshGallery(directory);
        }
    }

    private void SelectValidationFolder_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFolderDialog { Title = Text("SelectValidationFolder") };
        string initialDirectory = _validationDirectory ?? _trainingDirectory;
        if (Directory.Exists(initialDirectory))
        {
            dialog.InitialDirectory = initialDirectory;
        }
        if (dialog.ShowDialog(this) == true)
        {
            SetValidationDirectory(dialog.FolderName);
        }
    }

    private void ClearValidation_Click(object sender, RoutedEventArgs e) => SetValidationDirectory(null);

    private void SetValidationDirectory(string? directory)
    {
        _validationDirectory = directory;
        ValidationDirectoryText.Text = directory ?? Text("AutomaticValidation");
        ClearValidationButton.IsEnabled = directory is not null;
    }

    private async void SelectImage_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = Text("SelectImage"), Filter = Text("ImageFilter") };
        if (dialog.ShowDialog(this) == true)
        {
            _manualImagePath = dialog.FileName;
            ClearGallerySelection();
            _imagePath = dialog.FileName;
            SetFilePath(ImagePathText, _imagePath);
            await RefreshPredictionAsync();
        }
    }

    private async void SelectModel_Click(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = Text("SelectModel"), Filter = Text("ModelFilter") };
        if (dialog.ShowDialog(this) == true)
        {
            _modelPath = dialog.FileName;
            SetFilePath(ModelPathText, _modelPath);
            await RefreshPredictionAsync();
        }
    }

    private static void SetFilePath(TextBlock label, string path)
    {
        label.Text = Path.GetFileName(path);
        label.ToolTip = path;
    }

    private void RateInput_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (RateHint is null)
        {
            return;
        }
        if (TryReadLearningRate(out float rate))
        {
            Volatile.Write(ref _liveLearningRate, rate);
            RateHint.Text = (string)FindResource("RateHint");
        }
        else
        {
            RateHint.Text = Text("InvalidRate");
        }
    }

    private bool TryReadLearningRate(out float rate) =>
        float.TryParse(RateInput.Text, NumberStyles.Float, CultureInfo.CurrentCulture, out rate) && float.IsFinite(rate) && rate > 0;

    private async void Train_Click(object sender, RoutedEventArgs e)
    {
        if (_training is not null) return;
        if (!int.TryParse(EpochsInput.Text, out int epochs) || epochs <= 0 ||
            !int.TryParse(SeedInput.Text, out int seed) ||
            !int.TryParse(BatchInput.Text, out int batch) || batch <= 0 || !TryReadLearningRate(out float rate))
        {
            StatusText.Text = Text("InvalidSettings");
            return;
        }

        if (!int.TryParse(MaxInputSideInput.Text, out int maxSide) ||
            maxSide is < MinSupportedInputSide or > MaxSupportedInputSide)
        {
            StatusText.Text = Text("InvalidMaxInputSide");
            return;
        }

        var settings = new TrainingSettings(epochs, seed, rate, batch, maxSide, _validationDirectory);
        string modelPath = Path.Combine(_modelOutputDirectory, $"contour-{Guid.NewGuid():N}.bin");
        var run = new TrainingRun(Message("RunTitle", _runs.Count + 1, DateTime.Now), modelPath,
            settings, _trainingDirectory, _manualImagePath);
        _runs.Add(run);
        RunSelector.SelectedItem = run;
        await TrainSegmentAsync(run, epochs, batch, rate, continuing: false);
    }

    private async void ContinueTraining_Click(object sender, RoutedEventArgs e)
    {
        if (_training is not null || RunSelector.SelectedItem is not TrainingRun run)
        {
            return;
        }
        if (!int.TryParse(AdditionalEpochsInput.Text, out int epochs) || epochs <= 0 ||
            epochs > int.MaxValue - run.CompletedEpochs || !int.TryParse(BatchInput.Text, out int batch) ||
            batch <= 0 || !TryReadLearningRate(out float rate))
        {
            StatusText.Text = Text("InvalidContinuationSettings");
            return;
        }

        await TrainSegmentAsync(run, epochs, batch, rate, continuing: true);
    }

    private async Task TrainSegmentAsync(TrainingRun run, int epochs, int batch, float rate, bool continuing)
    {
        int firstEpoch = run.CompletedEpochs;
        int firstFrame = run.Frames.Count;
        using var cancellation = new CancellationTokenSource();
        CancellationToken token = cancellation.Token;
        _training = cancellation;
        _activeRun = run;
        run.EndMessage = null;
        Volatile.Write(ref _liveLearningRate, rate);
        _followLatest = true;
        SelectFrame(run.Frames.LastOrDefault());
        TrainingProgress.Maximum = firstEpoch + epochs;
        TrainingProgress.Value = firstEpoch;
        TrainingProgress.IsIndeterminate = firstFrame == 0;
        UpdateControls();
        StatusText.Text = continuing ? Message("Continuing", run.Title, firstEpoch, epochs) : Text("Training");
        var session = run.Session;

        try
        {
            var (report, completedEpochs) = await Task.Run(() =>
            {
                ReplayImage? preview = null;
                if (session is null)
                {
                    if (!Directory.Exists(run.TrainingDirectory))
                    {
                        throw new DirectoryNotFoundException(Message("DirectoryMissing", run.TrainingDirectory));
                    }
                    session = TrainingSession.Create(run.TrainingDirectory, run.Settings, cancellationToken: token);
                }
                var result = session.TrainMore(run.ModelPath, epochs, batch, rate, frame =>
                {
                    if (preview is null || preview.Path != frame.PreviewImage)
                    {
                        preview = new ReplayImage(frame.PreviewImage, LoadPreview(frame.PreviewImage));
                    }
                    var prediction = CreatePrediction(frame.PreviewCoefficients, preview.Bitmap.PixelWidth, preview.Bitmap.PixelHeight);
                    var replay = new ReplayFrame(frame, preview, prediction);
                    Dispatcher.Invoke(() =>
                    {
                        if (!token.IsCancellationRequested) ReceiveFrame(run, replay);
                    }, DispatcherPriority.Background, token);
                }, run.RequestedPreviewImage, () => Volatile.Read(ref _liveLearningRate), cancellationToken: token);
                return (result, session.CompletedEpochs);
            }, token);
            if (_closed)
            {
                return;
            }

            run.Report = report;
            run.CompletedEpochs = completedEpochs;
            run.LastBatchSize = batch;
            run.LastLearningRate = rate;
            TrainingProgress.Value = run.CompletedEpochs;
            if (ReferenceEquals(RunSelector.SelectedItem, run))
            {
                _modelPath = run.ModelPath;
                SetFilePath(ModelPathText, run.ModelPath);
                if (_galleryImagePath is null && _manualImagePath is null && run.Frames.LastOrDefault() is { } last)
                {
                    _imagePath = last.Frame.PreviewImage;
                    SetFilePath(ImagePathText, _imagePath);
                }
            }
            string lossName = Text("NormalizedBoundaryLoss");
            StatusText.Text = continuing ? Message("ContinuationResult", run.Title, run.CompletedEpochs, lossName, report.ValidationLoss)
                : Message("TrainingResult", report.TrainingImages, report.ValidationImages, lossName, report.TrainingLoss, report.ValidationLoss);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            RollBackSegment(run, firstFrame, Text("TrainingCanceled"));
        }
        catch (Exception ex) when (IsPreviewOrTrainingError(ex))
        {
            RollBackSegment(run, firstFrame, Message("TrainingError", ex.Message));
        }
        finally
        {
            run.Session = session;
            _training = null;
            _activeRun = null;
            if (!_closed)
            {
                UpdateIdleProgress(RunSelector.SelectedItem as TrainingRun);
                UpdateControls();
                UpdateRunSummary(RunSelector.SelectedItem as TrainingRun);
            }
        }
    }

    private void RollBackSegment(TrainingRun run, int firstFrame, string message)
    {
        run.EndMessage = message;
        if (_closed) return;

        var selected = FrameSelector.SelectedItem as ReplayFrame;
        bool selectedRun = ReferenceEquals(RunSelector.SelectedItem, run);
        bool restoreFrame = selectedRun && selected is not null && run.Frames.IndexOf(selected) >= firstFrame;
        _selectingFrame = true;
        while (run.Frames.Count > firstFrame)
        {
            run.Frames.RemoveAt(run.Frames.Count - 1);
        }
        _selectingFrame = false;
        if (restoreFrame)
        {
            _followLatest = true;
            SelectFrame(run.Frames.LastOrDefault());
        }
        TrainingProgress.Value = run.CompletedEpochs;
        TrainingProgress.Maximum = run.CompletedEpochs;
        StatusText.Text = message;
    }

    private void ReceiveFrame(TrainingRun run, ReplayFrame replay)
    {
        if (_closed)
        {
            return;
        }
        var frame = replay.Frame;
        run.Frames.Add(replay);
        TrainingProgress.IsIndeterminate = false;
        TrainingProgress.Value = frame.Epoch;
        if (CancelTrainingButton.IsEnabled)
        {
            StatusText.Text = Message("LiveProgress", run.Title, frame.Epoch, frame.TotalEpochs);
        }
        if (ReferenceEquals(RunSelector.SelectedItem, run))
        {
            UpdateRunSummary(run);
            if (_followLatest && _previewRequest is null)
            {
                SelectFrame(replay);
            }
        }
    }

    private void CancelTraining_Click(object sender, RoutedEventArgs e)
    {
        CancelTrainingButton.IsEnabled = false;
        StatusText.Text = Text("Canceling");
        _training?.Cancel();
    }

    private void UpdateControls()
    {
        bool idle = _training is null;
        FixedSettings.IsEnabled = idle;
        FileControls.IsEnabled = idle;
        TrainButton.IsEnabled = idle && !_predicting;
        ContinueTrainingButton.IsEnabled = idle && !_predicting && RunSelector.SelectedItem is TrainingRun;
        AdditionalEpochsInput.IsEnabled = ContinueTrainingButton.IsEnabled;
        CancelTrainingButton.IsEnabled = _training is { IsCancellationRequested: false };
        PredictButton.IsEnabled = _imagePath is not null && _modelPath is not null;
        UpdateBestButton(RunSelector.SelectedItem as TrainingRun);
    }

    private void RunSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var run = RunSelector.SelectedItem as TrainingRun;
        _selectingFrame = true;
        FrameSelector.ItemsSource = run?.Frames;
        _selectingFrame = false;
        RefreshGallery(run?.TrainingDirectory ?? _trainingDirectory);
        _followLatest = true;
        SelectFrame(run?.Frames.LastOrDefault());
        UpdateIdleProgress(run);
        UpdateControls();
        UpdateRunSummary(run);
    }

    private void UpdateIdleProgress(TrainingRun? run)
    {
        if (_training is not null) return;
        TrainingProgress.IsIndeterminate = false;
        TrainingProgress.Maximum = run?.CompletedEpochs ?? 0;
        TrainingProgress.Value = TrainingProgress.Maximum;
    }

    private void UpdateBestButton(TrainingRun? run) =>
        BestButton.IsEnabled = !_predicting && run?.Report is not null && !ReferenceEquals(_activeRun, run);

    private void FrameSelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_selectingFrame || FrameSelector.SelectedItem is not ReplayFrame replay)
        {
            return;
        }
        _followLatest = false;
        ShowFrame(replay);
    }

    private void LatestFrame_Click(object sender, RoutedEventArgs e)
    {
        _followLatest = true;
        SelectFrame((RunSelector.SelectedItem as TrainingRun)?.Frames.LastOrDefault());
    }

    private void SelectFrame(ReplayFrame? replay)
    {
        _predictionSource = null;
        _selectingFrame = true;
        FrameSelector.SelectedItem = replay;
        _selectingFrame = false;
        if (replay is not null)
        {
            ShowFrame(replay);
        }
        else
        {
            InvalidatePreview();
            ShowPreview(null, null, null, Text("WaitingForFrame"));
            ShowMetrics(null, null, null);
            if (_galleryImagePath is { } path)
            {
                _ = RenderPredictionAsync(path, Text("WaitingForFrame"));
            }
        }
    }

    private void ShowFrame(ReplayFrame replay)
    {
        _predictionSource = null;
        var frame = replay.Frame;
        var run = (TrainingRun)RunSelector.SelectedItem;
        string title = Message("ReplayPreview", replay.Title, run.Title);
        ShowMetrics(frame.TrainingLoss, frame.ValidationLoss, frame.LearningRate);
        if (_galleryImagePath is { } path && !SameImage(path, frame.PreviewImage))
        {
            _ = RenderPredictionAsync(path, title, snapshot: frame.Snapshot, snapshotRequired: true);
        }
        else
        {
            InvalidatePreview();
            ShowPreview(replay.Image.Bitmap, replay.Prediction, frame.PreviewImage, title);
            UpdateControls();
        }
    }

    private void UpdateRunSummary(TrainingRun? run)
    {
        RunSettingsText.Visibility = run is null ? Visibility.Collapsed : Visibility.Visible;
        RunSettingsText.Text = run is null ? string.Empty : Message("RunSettings",
            run.Settings.Seed, run.CompletedEpochs, run.LastBatchSize, run.LastLearningRate, run.Settings.MaxInputSide);
        RunSettingsText.ToolTip = run is null ? null : Message("RunSettingsHint",
            run.TrainingDirectory, run.Settings.ValidationDirectory ?? Text("AutomaticValidation"),
            run.RequestedPreviewImage ?? Text("AutomaticPreviewImage"));
        var last = run?.Frames.LastOrDefault()?.Frame;
        CheckpointTitle.Text = run?.Report is not null || last is not null
            ? Text("NormalizedBoundaryLoss") : (string)FindResource("Checkpoint");
        LatestButton.IsEnabled = last is not null;
        UpdateBestButton(run);
        BestButton.ToolTip = run?.Report is not null ? run.ModelPath : null;
        CheckpointSummary.Text = (run?.Report, last) switch
        {
            ({ } report, { } frame) => Message("CheckpointComparison", report.TrainingLoss, report.ValidationLoss,
                frame.Epoch, frame.TrainingLoss, frame.ValidationLoss),
            (null, { } frame) => Message("LatestComparison", run?.EndMessage ?? Text("BestPending"),
                frame.Epoch, frame.TrainingLoss, frame.ValidationLoss),
            _ => run?.EndMessage ?? Text("NoCheckpoint")
        };
    }

    private async void BestModel_Click(object sender, RoutedEventArgs e)
    {
        if (RunSelector.SelectedItem is not TrainingRun { Report: { } report } run || ReferenceEquals(run, _activeRun) ||
            run.Frames.LastOrDefault() is not { } replay)
        {
            return;
        }
        string imagePath = _galleryImagePath ?? replay.Frame.PreviewImage;
        var preview = SameImage(imagePath, replay.Frame.PreviewImage) ? replay.Image : null;
        await ShowModelPredictionAsync(imagePath, new ModelPreview(run.ModelPath, Message("BestPreview", run.Title), report), preview);
    }

    private async void Predict_Click(object sender, RoutedEventArgs e) => await RefreshPredictionAsync();

    private async Task RefreshPredictionAsync()
    {
        if (_imagePath is not { } imagePath)
        {
            StatusText.Text = Text("ImageRequired");
            UpdateControls();
            return;
        }
        await ShowModelPredictionAsync(imagePath, new ModelPreview(_modelPath, Text("PredictionPreview")));
    }

    private void ShowPreview(BitmapSource? bitmap, Prediction? prediction, string? imagePath, string title)
    {
        PreviewTitle.Text = title;
        PreviewTitle.ToolTip = imagePath is null ? title : $"{title}\n{imagePath}";
        OriginalImage.ToolTip = imagePath;
        OriginalImage.Source = bitmap;
        SyncDefaultGallerySelection(imagePath);
        EmptyPreview.Visibility = bitmap is null ? Visibility.Visible : Visibility.Collapsed;
        ImageSurface.Width = bitmap?.PixelWidth ?? 0;
        ImageSurface.Height = bitmap?.PixelHeight ?? 0;
        PredictedContour.StrokeThickness = Math.Max(ImageSurface.Width, ImageSurface.Height) / 180.0;
        ReferenceContour.StrokeThickness = PredictedContour.StrokeThickness * 0.75;
        PredictedContour.Data = prediction?.Geometry;
        _displayedCoefficients = prediction?.Values;
        OpenEpicyclesButton.IsEnabled = prediction is not null;
        CoefficientsGrid.ItemsSource = prediction?.Coefficients;
        FormulaText.Text = prediction?.Formula ?? string.Empty;
        _ = RefreshReferenceContourAsync();
    }

    private void OpenEpicycles_Click(object sender, RoutedEventArgs e)
    {
        if (_displayedCoefficients is not { } coefficients) return;
        string source = OriginalImage.ToolTip is string path
            ? $"{PreviewTitle.Text} · {Path.GetFileName(path)}" : PreviewTitle.Text;
        new FourierEpicycles.Wpf.MainWindow(coefficients, source) { Owner = this }.Show();
    }

    private async void ReferenceContour_Changed(object sender, RoutedEventArgs e) => await RefreshReferenceContourAsync();

    private async Task RefreshReferenceContourAsync()
    {
        if (_closed || ReferenceContour is null || ShowReferenceContour is null)
        {
            return;
        }

        ReferenceContour.Data = null;
        ShowReferenceContour.ToolTip = FindResource("ReferenceOverlayHint");
        if (ShowReferenceContour.IsChecked != true || OriginalImage.Source is not BitmapSource bitmap ||
            OriginalImage.ToolTip is not string imagePath)
        {
            return;
        }

        var result = await _referenceContours.GetValue(bitmap, source =>
            Task.Run(() => CreateReferenceContour(imagePath, source.PixelWidth, source.PixelHeight)));
        if (!_closed && ShowReferenceContour.IsChecked == true && ReferenceEquals(OriginalImage.Source, bitmap) &&
            Equals(OriginalImage.ToolTip, imagePath))
        {
            ReferenceContour.Data = result.Geometry;
            if (result.Error is { } error)
            {
                ShowReferenceContour.ToolTip = Message("ReferenceUnavailable", error);
            }
        }
    }

    private static ReferenceResult CreateReferenceContour(string imagePath, int width, int height)
    {
        try
        {
            return new ReferenceResult(CreateContourGeometry(ContourData.ReadLabel(imagePath), width, height), null);
        }
        catch (Exception ex) when (IsPreviewOrTrainingError(ex))
        {
            return new ReferenceResult(null, ex.Message);
        }
    }

    private void ShowMetrics(double? trainingLoss, double? validationLoss, float? rate)
    {
        string? lossName = trainingLoss is not null || validationLoss is not null ? Text("NormalizedBoundaryLoss") : null;
        TrainingLossLabel.Text = lossName is null ? (string)FindResource("TrainingLoss") : Message("TrainingLossLabel", lossName);
        ValidationLossLabel.Text = lossName is null ? (string)FindResource("ValidationLoss") : Message("ValidationLossLabel", lossName);
        TrainingLossText.Text = trainingLoss?.ToString("G5", CultureInfo.CurrentCulture) ?? "—";
        ValidationLossText.Text = validationLoss?.ToString("G5", CultureInfo.CurrentCulture) ?? "—";
        FrameRateText.Text = rate?.ToString("G5", CultureInfo.CurrentCulture) ?? "—";
    }

    private static BitmapSource LoadPreview(string path)
    {
        using var stream = File.OpenRead(path);
        var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = decoder.Frames[0];
        int stride = checked((int)(((long)frame.PixelWidth * frame.Format.BitsPerPixel + 7) / 8));
        var pixels = new byte[checked(stride * frame.PixelHeight)];
        frame.CopyPixels(pixels, stride, 0);
        // Freezing a decoder frame does not detach it from its thread-affine decoder.
        var bitmap = BitmapSource.Create(frame.PixelWidth, frame.PixelHeight, frame.DpiX, frame.DpiY,
            frame.Format, frame.Palette, pixels, stride);
        bitmap.Freeze();
        return bitmap;
    }

    private static StreamGeometry CreateContourGeometry(float[] coefficients, int width, int height)
    {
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
        return geometry;
    }

    private static Prediction CreatePrediction(float[] coefficients, int width, int height)
    {
        var geometry = CreateContourGeometry(coefficients, width, height);
        var rows = new CoefficientRow[coefficients.Length];
        rows[0] = CreateRow("x0", 0);
        rows[1] = CreateRow("y0", 1);
        for (int i = 2; i < rows.Length; i++)
        {
            int term = i - 2;
            char prefix = "abcd"[term % 4];
            rows[i] = CreateRow(string.Create(CultureInfo.InvariantCulture, $"{prefix}{term / 4 + 1}"), i);
        }
        return new Prediction(geometry, rows, ContourData.FormatFormula(coefficients), coefficients);

        CoefficientRow CreateRow(string name, int index) => new(name, coefficients[index].ToString("G9", CultureInfo.InvariantCulture));
    }

    private static bool IsPreviewOrTrainingError(Exception exception) =>
        exception is IOException or InvalidDataException or UnauthorizedAccessException or FormatException or
            NotSupportedException or COMException or ArgumentException or InvalidOperationException or OverflowException;

    private static string Text(string key) => Strings.GetString(key) ?? throw new MissingManifestResourceException(key);

    private static string Message(string key, params object[] arguments) =>
        string.Format(CultureInfo.CurrentCulture, Text(key), arguments);

    private sealed record Prediction(StreamGeometry Geometry, CoefficientRow[] Coefficients, string Formula, float[] Values);
    private sealed record ReferenceResult(StreamGeometry? Geometry, string? Error);
    private sealed record CoefficientRow(string Name, string Value)
    {
        public override string ToString() => $"{Name}: {Value}";
    }

    private sealed record ReplayImage(string Path, BitmapSource Bitmap)
    {
        public override string ToString() => System.IO.Path.GetFileName(Path);
    }

    private sealed record ReplayFrame(TrainingFrame Frame, ReplayImage Image, Prediction Prediction)
    {
        public string Title { get; } = Frame.Epoch == 0 ? Message("InitialFrame", Frame.TotalEpochs)
            : Message("EpochFrame", Frame.Epoch, Frame.TotalEpochs);

        public override string ToString() => Title;
    }

    private sealed class TrainingRun(string title, string modelPath, TrainingSettings settings,
        string trainingDirectory, string? requestedPreviewImage)
    {
        public string Title { get; } = title;
        public string ModelPath { get; } = modelPath;
        public TrainingSettings Settings { get; } = settings;
        public string TrainingDirectory { get; } = trainingDirectory;
        public string? RequestedPreviewImage { get; } = requestedPreviewImage;
        public ObservableCollection<ReplayFrame> Frames { get; } = [];
        public TrainingSession? Session { get; set; }
        public int CompletedEpochs { get; set; }
        public int LastBatchSize { get; set; } = settings.BatchSize;
        public float LastLearningRate { get; set; } = settings.LearningRate;
        public TrainingReport? Report { get; set; }
        public string? EndMessage { get; set; }

        public override string ToString() => Title;
    }
}