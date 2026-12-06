using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MathGraph.PentagonLab.Wpf;

/// <summary>演示五边形与其补图的闭环走访。</summary>
public partial class RingLesson : UserControl
{
    private const int VertexCount = 5;
    private const double VertexSize = 38;

    private static readonly (int From, int To)[] PolygonEdges = CreateEdges(1);
    private static readonly (int From, int To)[] StarEdges = CreateEdges(2);

    private readonly List<int> _visits = new(VertexCount + 1) { 0 };
    private readonly HashSet<int> _walkedEdges = new();
    private bool _showStar;
    private bool _reordered;

    private (int From, int To)[] CurrentEdges => _showStar ? StarEdges : PolygonEdges;

    /// <summary>初始化课程，从五边形的顶点 0 开始。</summary>
    public RingLesson()
    {
        InitializeComponent();
        Refresh();
    }

    private static (int From, int To)[] CreateEdges(int offset)
    {
        // 无向边只需列出正向偏移：±1 是相邻点，±2 是其余点对。
        var edges = new (int From, int To)[VertexCount];
        for (var vertex = 0; vertex < VertexCount; vertex++)
        {
            edges[vertex] = (vertex, (vertex + offset) % VertexCount);
        }

        return edges;
    }

    private void ShowPolygon_Click(object sender, RoutedEventArgs e)
    {
        _showStar = false;
        Restart();
    }

    private void ShowStar_Click(object sender, RoutedEventArgs e)
    {
        _showStar = true;
        Restart();
    }

    private void Restart_Click(object sender, RoutedEventArgs e) => Restart();

    private void Restart()
    {
        _walkedEdges.Clear();
        _visits.Clear();
        _visits.Add(0);
        _reordered = false;
        Refresh();
    }

    private void Next_Click(object sender, RoutedEventArgs e)
    {
        var current = _visits[_visits.Count - 1];
        var edges = CurrentEdges;
        for (var i = 0; i < edges.Length; i++)
        {
            var (from, to) = edges[i];
            if ((from == current || to == current) && _walkedEdges.Add(i))
            {
                _visits.Add(from == current ? to : from);
                Refresh();
                return;
            }
        }
    }

    private void Reorder_Click(object sender, RoutedEventArgs e)
    {
        _reordered = true;
        Refresh();
    }

    private void Refresh()
    {
        var complete = _walkedEdges.Count == CurrentEdges.Length;
        var current = _visits[_visits.Count - 1];
        ModeText.Text = GetText((_showStar, _reordered) switch
        {
            (true, true) => "StarReorderedTitle",
            (true, false) => "StarTitle",
            _ => "PolygonTitle"
        });
        PolygonButton.IsEnabled = _showStar;
        StarButton.IsEnabled = !_showStar;
        NextButton.IsEnabled = !complete;
        ReorderButton.IsEnabled = complete && !_reordered;
        ProgressText.Text = complete
            ? string.Format(GetText("WalkComplete"), CurrentEdges.Length, current)
            : string.Format(GetText("WalkProgress"), _walkedEdges.Count, CurrentEdges.Length, current);
        SequenceText.Text = string.Format(GetText("VisitSequence"), string.Join(" → ", _visits));
        ExplanationText.Visibility = _reordered ? Visibility.Visible : Visibility.Collapsed;
        ExplanationText.Text = GetText(_showStar ? "StarReordered" : "PolygonReordered");
        DrawDiagram(current);
    }

    private void DrawDiagram(int current)
    {
        Diagram.Children.Clear();
        var positions = new Point[VertexCount];
        for (var slot = 0; slot < VertexCount; slot++)
        {
            var vertex = _reordered ? _visits[slot] : slot;
            var angle = 2 * Math.PI * slot / VertexCount - Math.PI / 2;
            positions[vertex] = new Point(
                Diagram.Width / 2 + 125 * Math.Cos(angle),
                Diagram.Height / 2 + 125 * Math.Sin(angle));
        }

        var pendingBrush = (Brush)FindResource("PendingEdgeBrush");
        var walkedBrush = (Brush)FindResource("WalkedEdgeBrush");
        var currentBrush = (Brush)FindResource("CurrentBrush");
        var edges = CurrentEdges;
        for (var i = 0; i < edges.Length; i++)
        {
            var (from, to) = edges[i];
            var walked = _walkedEdges.Contains(i);
            var line = new Line
            {
                X1 = positions[from].X,
                Y1 = positions[from].Y,
                X2 = positions[to].X,
                Y2 = positions[to].Y,
                Stroke = walked ? walkedBrush : pendingBrush,
                StrokeThickness = walked ? 5 : 3
            };
            Canvas.SetZIndex(line, walked ? 1 : 0);
            Diagram.Children.Add(line);
        }

        for (var vertex = 0; vertex < VertexCount; vertex++)
        {
            var active = vertex == current;
            var marker = new Border
            {
                Width = VertexSize,
                Height = VertexSize,
                CornerRadius = new CornerRadius(VertexSize / 2),
                BorderThickness = new Thickness(2),
                BorderBrush = active ? currentBrush : walkedBrush,
                Background = active ? currentBrush : Brushes.White,
                Child = new TextBlock
                {
                    Text = vertex.ToString(),
                    FontSize = 18,
                    FontWeight = FontWeights.SemiBold,
                    Foreground = active ? Brushes.White : walkedBrush,
                    HorizontalAlignment = HorizontalAlignment.Center,
                    VerticalAlignment = VerticalAlignment.Center
                }
            };
            Canvas.SetLeft(marker, positions[vertex].X - VertexSize / 2);
            Canvas.SetTop(marker, positions[vertex].Y - VertexSize / 2);
            Canvas.SetZIndex(marker, 2);
            Diagram.Children.Add(marker);
        }
    }

    private string GetText(string key) => (string)FindResource(key);
}
