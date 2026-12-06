using System;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MathGraph.PentagonLab.Wpf;

/// <summary>演示五边形环的分组展开与折叠。</summary>
public partial class BlocksLesson : UserControl
{
    private const string GroupNames = "ABCDE";
    private const int CycleSize = 5;
    private const double GroupRadius = 54;

    /// <summary>初始化课程，先显示五点模板。</summary>
    public BlocksLesson()
    {
        InitializeComponent();
        for (var group = 0; group < CycleSize; group++)
        {
            PrimaryGroup.Items.Add(CreateGroupOption(group));
        }

        PrimaryGroup.SelectedIndex = 0;
        RefreshComparisonOptions();
        PrimaryGroup.SelectionChanged += PrimaryGroup_SelectionChanged;
        ComparisonGroup.SelectionChanged += ComparisonGroup_SelectionChanged;
        Refresh();
    }

    private ComboBoxItem CreateGroupOption(int group) => new()
    {
        Tag = group,
        Content = string.Format(GetText("GroupLabel"), GroupNames[group])
    };

    private void Step_Click(object sender, RoutedEventArgs e) => Refresh();

    private void PrimaryGroup_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        ComparisonGroup.SelectionChanged -= ComparisonGroup_SelectionChanged;
        RefreshComparisonOptions();
        ComparisonGroup.SelectionChanged += ComparisonGroup_SelectionChanged;
        Refresh();
    }

    private void ComparisonGroup_SelectionChanged(object sender, SelectionChangedEventArgs e) => Refresh();

    private void RefreshComparisonOptions()
    {
        var previous = (ComparisonGroup.SelectedItem as ComboBoxItem)?.Tag;
        ComparisonGroup.Items.Clear();
        ComparisonGroup.Items.Add(new ComboBoxItem { Content = GetText("SingleGroupOption") });
        ComparisonGroup.SelectedIndex = 0;
        for (var group = 0; group < CycleSize; group++)
        {
            if (group == PrimaryGroup.SelectedIndex)
            {
                continue;
            }

            var option = CreateGroupOption(group);
            ComparisonGroup.Items.Add(option);
            if (previous is int previousGroup && previousGroup == group)
            {
                ComparisonGroup.SelectedItem = option;
            }
        }
    }

    private void Refresh()
    {
        var expanded = ExpandedStep.IsChecked == true;
        var folded = !expanded && TemplateStep.IsChecked != true;
        var primary = PrimaryGroup.SelectedIndex;
        var comparison = (ComparisonGroup.SelectedItem as ComboBoxItem)?.Tag is int group ? group : -1;
        var adjacent = comparison >= 0 && (Next(primary) == comparison || Next(comparison) == primary);
        var summary = GetText(expanded ? "ExpandedSummary" : folded ? "FoldedSummary" : "TemplateSummary");
        StepSummary.Text = summary;
        GroupOptions.Visibility = ExpandedLegend.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;

        Diagram.Children.Clear();
        var centers = CyclePositions(new Point(Diagram.Width / 2, Diagram.Height / 2 + 9), 137);
        if (expanded)
        {
            GroupSummary.Text = comparison < 0
                ? string.Format(GetText("SingleGroupSummary"), GroupNames[primary])
                : string.Format(GetText(adjacent ? "AdjacentSummary" : "NonAdjacentSummary"),
                    GroupNames[primary], GroupNames[comparison]);
            AutomationProperties.SetName(Diagram, $"{summary} {GroupSummary.Text}");
            DrawExpanded(centers, primary, comparison, adjacent);
        }
        else
        {
            AutomationProperties.SetName(Diagram, summary);
            DrawCycle(centers, GetBrush(folded ? "CrossEdgeBrush" : "InnerEdgeBrush"), 3);
            for (var i = 0; i < CycleSize; i++)
            {
                DrawCircle(centers[i], folded ? 32 : 20, GetBrush("GroupFillBrush"), GetBrush("InnerEdgeBrush"), 2);
                DrawLabel(centers[i], GroupNames[i].ToString(), 20, GetBrush("InnerEdgeBrush"));
            }
        }
    }

    private void DrawExpanded(Point[] centers, int primary, int comparison, bool adjacent)
    {
        var inner = GetBrush("InnerEdgeBrush");
        var muted = GetBrush("MutedEdgeBrush");
        var groupFill = GetBrush("GroupFillBrush");
        var mutedFill = GetBrush("MutedFillBrush");
        var vertices = new Point[CycleSize][];
        for (var group = 0; group < CycleSize; group++)
        {
            var selected = group == primary || group == comparison;
            DrawCircle(centers[group], GroupRadius, selected ? groupFill : mutedFill, selected ? inner : muted, 1.5);
            vertices[group] = CyclePositions(centers[group], 38);
        }

        if (adjacent)
        {
            var cross = GetBrush("CrossEdgeBrush");
            foreach (var from in vertices[primary])
            {
                foreach (var to in vertices[comparison])
                {
                    DrawEdge(from, to, cross, 1.2, 0.56);
                }
            }
        }

        for (var group = 0; group < CycleSize; group++)
        {
            var selected = group == primary || group == comparison;
            var edge = selected ? inner : muted;
            DrawCycle(vertices[group], edge, selected ? 2.4 : 1.5);
            DrawCircle(centers[group], 12, selected ? groupFill : mutedFill, null, 0);
            DrawLabel(centers[group], GroupNames[group].ToString(), 16, selected ? inner : Brushes.DarkSlateGray);
            for (var vertex = 0; vertex < CycleSize; vertex++)
            {
                var position = vertices[group][vertex];
                DrawCircle(position, 9, Brushes.White, edge, 1.5);
                DrawLabel(position, vertex.ToString(), 11, selected ? inner : Brushes.DarkSlateGray);
            }
        }
    }

    private static int Next(int index) => (index + 1) % CycleSize;

    private static Point[] CyclePositions(Point center, double radius)
    {
        var positions = new Point[CycleSize];
        for (var i = 0; i < CycleSize; i++)
        {
            var angle = 2 * Math.PI * i / CycleSize - Math.PI / 2;
            positions[i] = center + new Vector(radius * Math.Cos(angle), radius * Math.Sin(angle));
        }

        return positions;
    }

    private void DrawCycle(Point[] positions, Brush brush, double thickness)
    {
        for (var i = 0; i < CycleSize; i++)
        {
            DrawEdge(positions[i], positions[Next(i)], brush, thickness);
        }
    }

    private void DrawEdge(Point from, Point to, Brush brush, double thickness, double opacity = 1)
    {
        Diagram.Children.Add(new Line
        {
            X1 = from.X, Y1 = from.Y, X2 = to.X, Y2 = to.Y,
            Stroke = brush, StrokeThickness = thickness, Opacity = opacity
        });
    }

    private void DrawCircle(Point center, double radius, Brush fill, Brush? stroke, double thickness)
    {
        var circle = new Ellipse
        {
            Width = 2 * radius, Height = 2 * radius,
            Fill = fill, Stroke = stroke, StrokeThickness = thickness
        };
        Canvas.SetLeft(circle, center.X - radius);
        Canvas.SetTop(circle, center.Y - radius);
        Diagram.Children.Add(circle);
    }

    private void DrawLabel(Point center, string text, double size, Brush brush)
    {
        var label = new TextBlock { Text = text, FontSize = size, FontWeight = FontWeights.SemiBold, Foreground = brush };
        label.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
        Canvas.SetLeft(label, center.X - label.DesiredSize.Width / 2);
        Canvas.SetTop(label, center.Y - label.DesiredSize.Height / 2);
        Diagram.Children.Add(label);
    }

    private string GetText(string key) => (string)FindResource(key);

    private Brush GetBrush(string key) => (Brush)FindResource(key);
}
