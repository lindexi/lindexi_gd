using System.IO;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        Directory.SetCurrentDirectory(AppContext.BaseDirectory);
        var source = new BitmapImage(new Uri(Path.GetFullPath("Source.png")));
        var image = new FormatConvertedBitmap(source, PixelFormats.Pbgra32, null, 0);
        var crop = new CroppedBitmap(image, new Int32Rect(220, 146, 1100, 764));
        var art = new TransformedBitmap(crop, new ScaleTransform(0.5, 0.5));
        Directory.CreateDirectory("Output/ControlCenter");
        Save(art, "Output/ControlCenter/Keyboard.png");
        var preview = new DrawingVisual();
        using (var dc = preview.RenderOpen())
        {
            dc.DrawRectangle(Brushes.GhostWhite, null, new Rect(0, 0, 550, 382));
            dc.DrawRectangle(new SolidColorBrush(Color.FromRgb(32, 37, 54)), null, new Rect(550, 0, 550, 382));
            dc.DrawImage(art, new Rect(0, 0, 550, 382));
            dc.DrawImage(art, new Rect(550, 0, 550, 382));
        }
        var rendered = new RenderTargetBitmap(1100, 382, 96, 96, PixelFormats.Pbgra32);
        rendered.Render(preview);
        Save(rendered, "Output/Preview.png");
    }

    private static void Save(BitmapSource image, string path)
    {
        using var stream = File.Create(path);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(stream);
        Console.WriteLine($"Path={path} Size={image.PixelWidth}x{image.PixelHeight} Bytes={stream.Length}");
    }
}
