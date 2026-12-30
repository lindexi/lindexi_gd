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
        Directory.CreateDirectory("Icons");
        int[] sizes = [16, 20, 24, 32, 40, 48, 64, 128, 256];
        var frames = sizes.Select(Render).ToArray();
        var pngs = frames.Select(Encode).ToArray();
        File.WriteAllBytes("Icons/XiaoXiIme.png", pngs[^1]);
        using (var writer = new BinaryWriter(File.Create("Icons/XiaoXiIme.ico")))
        {
            writer.Write((ushort)0);
            writer.Write((ushort)1);
            writer.Write((ushort)sizes.Length);
            int offset = 6 + 16 * sizes.Length;
            for (int i = 0; i < sizes.Length; i++)
            {
                writer.Write((byte)sizes[i]);
                writer.Write((byte)sizes[i]);
                writer.Write((ushort)0);
                writer.Write((ushort)1);
                writer.Write((ushort)32);
                writer.Write(pngs[i].Length);
                writer.Write(offset);
                offset += pngs[i].Length;
            }
            foreach (var png in pngs) writer.Write(png);
        }
        using var file = File.OpenRead("Icons/XiaoXiIme.ico");
        var decoded = new IconBitmapDecoder(file, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        if (!decoded.Frames.Select(f => f.PixelWidth).Order().SequenceEqual(sizes))
            throw new InvalidDataException("Unexpected ICO frame sizes");
        Console.WriteLine($"Frames={string.Join(',', sizes)} Bytes={file.Length}");
        var preview = new DrawingVisual();
        using (var dc = preview.RenderOpen())
        {
            for (int row = 0; row < 2; row++)
            {
                int y = row * 160;
                dc.DrawRectangle(row == 0 ? Brushes.GhostWhite : new SolidColorBrush(Color.FromRgb(30, 32, 47)), null, new Rect(0, y, 624, 160));
                int x = 24;
                foreach (var frame in decoded.Frames.Where(f => f.PixelWidth <= 128).OrderBy(f => f.PixelWidth))
                {
                    int size = frame.PixelWidth;
                    dc.DrawImage(frame, new Rect(x, y + 80 - size / 2, size, size));
                    x += size + 28;
                }
            }
        }
        var image = new RenderTargetBitmap(624, 320, 96, 96, PixelFormats.Pbgra32);
        image.Render(preview);
        File.WriteAllBytes("Icons/Preview.png", Encode(image));
    }

    private static BitmapSource Render(int size)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.PushTransform(new ScaleTransform(8.0 * size / 100, 8.0 * size / 100));
            var fill = new LinearGradientBrush
            {
                StartPoint = new Point(0.15, 0), EndPoint = new Point(0.85, 1),
                GradientStops = { new(Color.FromRgb(147, 112, 255), 0), new(Color.FromRgb(110, 65, 243), 0.5), new(Color.FromRgb(73, 44, 205), 1) }
            };
            dc.DrawRoundedRectangle(fill, null, new Rect(0, 0, 100, 100), 23, 23);
            var pen = new Pen(Brushes.White, size <= 20 ? 7.5 : 6.6)
            {
                StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round
            };
            var glyph = Geometry.Parse("M32,17 Q53,22 70,32 M68,16 Q54,28 29,33 M17,44 H83 M44,36 Q37,53 17,65 M34,75 V59 H75 V72 Q75,77 68,75 M54,50 V84");
            dc.DrawGeometry(null, pen, glyph);
            dc.Pop();
        }
        var bitmap = new RenderTargetBitmap(size * 8, size * 8, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(visual);
        return new TransformedBitmap(bitmap, new ScaleTransform(0.125, 0.125));
    }

    private static byte[] Encode(BitmapSource image)
    {
        using var stream = new MemoryStream();
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(image));
        encoder.Save(stream);
        return stream.ToArray();
    }
}
