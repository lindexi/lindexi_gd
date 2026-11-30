using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;

namespace FourierContour.Wpf;

public partial class MainWindow
{
    private string? _galleryDirectory;
    private string? _galleryImagePath;
    private bool _selectingGallery;
    private CancellationTokenSource? _galleryRequest;
    private CancellationTokenSource? _previewRequest;
    private ModelPreview? _predictionSource;
    private (BitmapSource Bitmap, int MaxInputSide, NetworkImage Input)? _previewInput;

    private void RefreshGallery(string directory)
    {
        if (SameImage(_galleryDirectory, directory)) return;

        _galleryDirectory = directory;
        _selectingGallery = true;
        GallerySelector.ItemsSource = null;
        _selectingGallery = false;
        if (_galleryImagePath is not null)
        {
            _galleryImagePath = null;
            SetPredictionImage(_manualImagePath);
        }
        UpdateGalleryButtons();
        _ = LoadGalleryAsync(directory);
    }

    private async Task LoadGalleryAsync(string directory)
    {
        _galleryRequest?.Cancel();
        using var request = new CancellationTokenSource();
        _galleryRequest = request;
        var token = request.Token;
        try
        {
            var images = await Task.Run(() =>
            {
                var entries = new List<GalleryImage>();
                if (Directory.Exists(directory))
                {
                    foreach (string path in Directory.EnumerateFiles(directory))
                    {
                        token.ThrowIfCancellationRequested();
                        if (Path.GetExtension(path).ToUpperInvariant() is ".PNG" or ".JPG" or ".JPEG" or ".BMP" or ".GIF" or ".TIF" or ".TIFF")
                        {
                            entries.Add(new GalleryImage(Path.GetFileName(path), path));
                        }
                    }
                }
                entries.Sort((left, right) => StringComparer.Ordinal.Compare(left.Name, right.Name));
                return entries;
            }, token);
            if (!_closed && !token.IsCancellationRequested)
            {
                GallerySelector.ItemsSource = images;
                SyncDefaultGallerySelection(OriginalImage.ToolTip as string);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A newer directory selection owns the list now.
        }
        catch (Exception ex) when (IsPreviewOrTrainingError(ex))
        {
            if (!_closed && !token.IsCancellationRequested && _training is null)
            {
                StatusText.Text = Message("GalleryError", ex.Message);
            }
        }
        finally
        {
            if (ReferenceEquals(_galleryRequest, request)) _galleryRequest = null;
        }
    }

    private void ClearGallerySelection()
    {
        _galleryImagePath = null;
        _selectingGallery = true;
        GallerySelector.SelectedIndex = -1;
        _selectingGallery = false;
        UpdateGalleryButtons();
    }

    private void SyncDefaultGallerySelection(string? imagePath)
    {
        if (_galleryImagePath is null)
        {
            _selectingGallery = true;
            GallerySelector.SelectedItem = imagePath is null ? null : (GallerySelector.ItemsSource as List<GalleryImage>)?
                .Find(image => SameImage(image.Path, imagePath));
            _selectingGallery = false;
        }
        UpdateGalleryButtons();
    }

    private void UpdateGalleryButtons()
    {
        int index = GallerySelector.SelectedIndex;
        int count = GallerySelector.Items.Count;
        GallerySelector.IsEnabled = count > 0;
        PreviousImageButton.IsEnabled = count > 0 && index != 0;
        NextImageButton.IsEnabled = index + 1 < count;
    }

    private void PreviousImage_Click(object sender, RoutedEventArgs e) =>
        GallerySelector.SelectedIndex = GallerySelector.SelectedIndex < 0 ? GallerySelector.Items.Count - 1
            : Math.Max(0, GallerySelector.SelectedIndex - 1);

    private void NextImage_Click(object sender, RoutedEventArgs e) =>
        GallerySelector.SelectedIndex = Math.Min(GallerySelector.Items.Count - 1, GallerySelector.SelectedIndex + 1);

    private async void GallerySelector_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_selectingGallery || GallerySelector.SelectedItem is not GalleryImage image) return;

        _galleryImagePath = image.Path;
        SetPredictionImage(image.Path);
        UpdateGalleryButtons();
        if (FrameSelector.SelectedItem is ReplayFrame replay)
        {
            ShowFrame(replay);
        }
        else if (_predictionSource is { } source)
        {
            await ShowModelPredictionAsync(image.Path, source);
        }
        else
        {
            await RenderPredictionAsync(image.Path, Text("PredictionPreview"));
        }
    }

    private void SetPredictionImage(string? path)
    {
        _imagePath = path;
        if (path is not null)
        {
            SetFilePath(ImagePathText, path);
        }
        else
        {
            ImagePathText.Text = (string)FindResource("NoImage");
            ImagePathText.ToolTip = null;
        }
    }

    private Task ShowModelPredictionAsync(string imagePath, ModelPreview source, ReplayImage? preview = null)
    {
        _predictionSource = source;
        _followLatest = false;
        _selectingFrame = true;
        FrameSelector.SelectedItem = null;
        _selectingFrame = false;
        ShowMetrics(source.Report?.TrainingLoss, source.Report?.ValidationLoss, null);
        return RenderPredictionAsync(imagePath, source.Title, source, preview);
    }

    private void InvalidatePreview()
    {
        _previewRequest?.Cancel();
        _previewRequest = null;
        _predicting = false;
    }

    private async Task RenderPredictionAsync(string imagePath, string title, ModelPreview? source = null,
        ReplayImage? preview = null, ContourModel? snapshot = null, bool snapshotRequired = false)
    {
        InvalidatePreview();
        using var request = new CancellationTokenSource();
        _previewRequest = request;
        var token = request.Token;
        _predicting = source is not null;
        UpdateControls();
        var currentBitmap = preview?.Bitmap ?? (OriginalImage.ToolTip is string currentPath && SameImage(currentPath, imagePath)
            ? OriginalImage.Source as BitmapSource : null);
        ShowPreview(currentBitmap, null, imagePath, title);

        string errorMessage = "ImageError";
        bool showStatus = _training is null && !snapshotRequired;
        try
        {
            if (showStatus) StatusText.Text = Text(currentBitmap is null ? "ReadingImage" : "LoadingModel");
            var bitmap = currentBitmap ?? await Task.Run(() => LoadPreview(imagePath), token);
            if (_closed || token.IsCancellationRequested) return;
            ShowPreview(bitmap, null, imagePath, title);

            var model = snapshot ?? source?.Model;
            if (model is null && source?.Path is { } modelPath)
            {
                errorMessage = "ModelError";
                if (showStatus && _training is null) StatusText.Text = Text("LoadingModel");
                model = await Task.Run(() => ContourModel.Load(modelPath), token);
                if (_closed || token.IsCancellationRequested) return;
                source.Model = model;
            }
            if (model is null)
            {
                if (snapshotRequired) PreviewTitle.ToolTip = $"{title}\n{imagePath}\n{Text("SnapshotUnavailable")}";
                else if (showStatus && _training is null) StatusText.Text = Text("ModelRequired");
                return;
            }

            errorMessage = "PredictionError";
            if (showStatus && _training is null) StatusText.Text = Text("Predicting");
            var cachedInput = _previewInput is { } cached && ReferenceEquals(cached.Bitmap, bitmap) &&
                cached.MaxInputSide == model.MaxInputSide ? cached.Input : null;
            var (input, prediction) = await Task.Run(() =>
            {
                var networkInput = cachedInput ?? ContourData.ReadNetworkImage(imagePath, model.MaxInputSide);
                token.ThrowIfCancellationRequested();
                var coefficients = model.Predict(networkInput);
                return (networkInput, CreatePrediction(coefficients, bitmap.PixelWidth, bitmap.PixelHeight));
            }, token);
            if (_closed || token.IsCancellationRequested) return;
            _previewInput = (bitmap, model.MaxInputSide, input);
            ShowPreview(bitmap, prediction, imagePath, title);
            if (showStatus && _training is null)
            {
                StatusText.Text = source?.Report is not null && source.Path is { } bestPath
                    ? Message("BestModelPath", bestPath) : Text("Completed");
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            // A newer selection owns the preview now.
        }
        catch (Exception ex) when (IsPreviewOrTrainingError(ex))
        {
            if (!_closed && !token.IsCancellationRequested)
            {
                string message = Message(errorMessage, ex.Message);
                PreviewTitle.ToolTip = $"{title}\n{imagePath}\n{message}";
                if (_training is null) StatusText.Text = message;
            }
        }
        finally
        {
            if (ReferenceEquals(_previewRequest, request))
            {
                _previewRequest = null;
                _predicting = false;
                if (!_closed)
                {
                    UpdateControls();
                    // Keep the selected frame stable during inference, then catch up in one step.
                    if (_followLatest && RunSelector.SelectedItem is TrainingRun run &&
                        run.Frames.LastOrDefault() is { } last && !ReferenceEquals(FrameSelector.SelectedItem, last))
                    {
                        SelectFrame(last);
                    }
                }
            }
        }
    }

    private static bool SameImage(string? left, string? right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    private sealed record GalleryImage(string Name, string Path);
    private sealed record ModelPreview(string? Path, string Title, TrainingReport? Report = null)
    {
        public ContourModel? Model { get; set; }
    }
}
