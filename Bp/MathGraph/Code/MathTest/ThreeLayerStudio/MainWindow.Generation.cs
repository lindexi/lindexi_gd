using System.Windows;

namespace GraphStudio;

public partial class MainWindow
{
    internal void Generate(int m, int n, string input, string output)
    {
        double height = Math.Max(500, (m + n - 1) * 76);
        ThreeLayerGraph.Create(_session.Document, m, n, input, output, height);
        LoadDocument();
        MarkChanged();
        Loaded += (_, _) =>
        {
            var size = _canvas.RenderSize;
            double scale = Math.Min(size.Width / 840, size.Height / height);
            if (scale <= 0) return;
            _canvas.View.Zoom(new Point(), Math.Log(scale, 1.2), size);
            _canvas.View.Pan(new Vector((size.Width - 840 * scale) / 2, (size.Height - height * scale) / 2), size);
            _canvas.InvalidateVisual();
        };
    }
}

internal static class ThreeLayerGraph
{
    internal static void Create(GraphDocument document, int m, int n, string input, string output, double height)
    {
        bool[,] orientation = EdgeOrientation.Solve(m, n);
        Vertex[] Column(int count, int x) => Enumerable.Range(0, count)
            .Select(i => document.AddVertex(new Point(x, height * (i + 0.5) / count))).ToArray();

        Vertex[] first = Column(m, 170);
        Vertex[] middle = Column(m + n - 1, 420);
        Vertex[] last = Column(n, 670);
        Vertex[] outer = [.. first, .. last];
        int[] middleInputs = new int[middle.Length];
        void Style(Vertex point, int inDegree)
        {
            if (m != n && inDegree == n)
                document.Replace(point with { Fill = 0xFFF1E6FF, Border = 0xFF783BB3, BorderWidth = 3 });
        }

        void Connect(Vertex from, Vertex to)
        {
            var edge = document.AddEdge(from.Id, to.Id, true) ?? throw new InvalidOperationException(Strings.Get("InvalidDocument"));
            document.Replace(edge with { Color = from.X < to.X ? 0xFF275F99 : 0xFFC35B19, Width = 1.5 });
        }

        for (int i = 0; i < outer.Length; i++)
        {
            bool isInput = i < m;
            var point = outer[i];
            int inDegree = isInput ? 1 : 0;
            for (int j = 0; j < middle.Length; j++)
            {
                if (orientation[i, j])
                {
                    Connect(point, middle[j]);
                    middleInputs[j]++;
                }
                else
                {
                    Connect(middle[j], point);
                    inDegree++;
                }
            }
            Style(point, inDegree);
            var port = document.AddVertex(new Point(isInput ? 52 : 788, point.Y));
            document.Replace(port with
            {
                Text = string.Format(isInput ? input : output, isInput ? i + 1 : i - m + 1),
                Fill = 0xFFF1F3F6, FontSize = 11
            });
            if (isInput) Connect(port, point);
            else Connect(point, port);
        }
        for (int j = 0; j < middle.Length; j++)
            Style(middle[j], middleInputs[j]);
    }
}
