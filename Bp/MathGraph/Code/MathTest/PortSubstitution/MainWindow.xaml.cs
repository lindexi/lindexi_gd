using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;

namespace MathGraph.PortSubstitution;

public partial class MainWindow : Window
{
    private SubstitutionGraph graph = new();
    private sealed record Box(string Path, double W, double H, List<(Box Child, double X, double Y)> Children);
    public MainWindow() { InitializeComponent(); Draw(); }
    private void ResetClick(object sender, RoutedEventArgs e) { graph = new(); Draw(); }
    private void UndoClick(object sender, RoutedEventArgs e) { graph.Collapse(graph.Expanded[^1]); Draw(); }

    private Box Measure(string path, HashSet<string> open)
    {
        if (path.Length > 0 && !open.Contains(path)) return new(path,76,48,[]);
        var cols = graph.Template.Columns.AsEnumerable();
        if (!graph.Directions[path]) cols = cols.Reverse();
        var columns = cols.Select(col => col.Select(n => Measure(SubstitutionGraph.Child(path,n),open)).ToArray()).ToArray();
        double Height(Box[] col) => col.Sum(b => b.H) + (col.Length - 1)*30;
        double h = columns.Max(Height), x = 16;
        List<(Box,double,double)> children = [];
        foreach (var col in columns)
        {
            double width = col.Max(b => b.W), y = 28 + (h - Height(col))/2;
            foreach (var b in col) { children.Add((b,x + (width-b.W)/2,y)); y += b.H+30; }
            x += width + 84;
        }
        return new(path,x-84+16,h+44,children);
    }

    private void Draw()
    {
        Surface.Children.Clear();
        var root = Measure("", graph.Expanded.ToHashSet());
        var bounds = new Dictionary<string,Rect>();
        void Put(UIElement item,double x,double y) { Canvas.SetLeft(item,x); Canvas.SetTop(item,y); Surface.Children.Add(item); }
        void Place(Box box,double x,double y)
        {
            if (box.Children.Count == 0) { bounds[box.Path] = new(x,y,box.W,box.H); return; }
            if (box.Path.Length != 0)
            {
                Put(new Rectangle {Width=box.W, Height=box.H, Stroke=Brushes.SteelBlue, StrokeDashArray=new(){5,3}},x,y);
                Put(new TextBlock {Text=box.Path+(graph.Directions[box.Path]?"　正向":"　反向"),Foreground=Brushes.Navy},x+4,y+2);
            }
            foreach (var (child,dx,dy) in box.Children) Place(child,x+dx,y+dy);
        }
        Place(root,115,16);
        void Boundary(string prefix,int count,double x)
        {
            for (int i=0;i<count;i++) bounds[prefix+i] = new(x,16 + root.H*(i+0.5)/count-18,56,36);
        }
        Boundary("S",graph.Template.Boundary.Inputs.Length,8); Boundary("T",graph.Template.Boundary.Outputs.Length,root.W+166);
        Surface.Width = root.W+232; Surface.Height = root.H+42;
        var incoming=graph.Wires.ToLookup(w=>w.To.Node); var outgoing=graph.Wires.ToLookup(w=>w.From.Node);
        Point Pin(Port p,bool input)
        {
            var r=bounds[p.Node]; int n=input?incoming[p.Node].Count():outgoing[p.Node].Count();
            return new(input?r.Left:r.Right,r.Top+r.Height*(p.Slot+1)/(n+1));
        }
        string Describe(Wire w) => $"层 {graph.Layer(w.From.Node)} → {graph.Layer(w.To.Node)}　 {w.From.Node}:{w.From.Slot} → {w.To.Node}:{w.To.Slot}";
        foreach (var w in graph.Wires)
        {
            var a=Pin(w.From,false); var b=Pin(w.To,true); double mid=(a.X+b.X)/2;
            var curve=new StreamGeometry();
            using (var ctx=curve.Open())
            {
                ctx.BeginFigure(a,false,false);
                ctx.BezierTo(new(mid,a.Y),new(mid,b.Y),b,true,false);
            }
            Surface.Children.Add(new System.Windows.Shapes.Path {Data=curve, Stroke=Brushes.SlateGray,StrokeThickness=1.5,ToolTip=Describe(w)});
            Surface.Children.Add(new Polygon {Points=new(){b,new(b.X-8,b.Y-3),new(b.X-8,b.Y+3)},Fill=Brushes.SlateGray});
        }
        foreach (var (path,r) in bounds)
        {
            bool expandable=graph.Directions.TryGetValue(path,out var forward);
            var degree=$"{incoming[path].Count()}→{outgoing[path].Count()}";
            bool terminal=!incoming[path].Any() || !outgoing[path].Any();
            string label=terminal ? path : $"{path.Split('/')[^1]}　{degree}";
            FrameworkElement item;
            if (expandable)
            {
                var button=new Button {Content=label,Background=forward?Brushes.PaleGreen:Brushes.Moccasin};
                button.Click+=(_,_)=>{graph.Expand(path);Draw();};
                item=button;
            }
            else item=new Border {Background=terminal?Brushes.LightBlue:Brushes.Gainsboro,CornerRadius=new(4),Child=new TextBlock {Text=label,HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center}};
            item.Width=r.Width;item.Height=r.Height;item.ToolTip=$"第 {graph.Layer(path)} 层 · {path} · {degree}";
            item.MouseRightButtonUp+=(_,e)=>{int split=path.LastIndexOf('/');if (split>=0){graph.Collapse(path[..split]);Draw();e.Handled=true;}};
            Put(item,r.X,r.Y);
        }
        Undo.IsEnabled=graph.Expanded.Count!=0; Stats.Text=$"真实点 {graph.LeafCount}　有向边 {graph.Wires.Count}　已展开 {graph.Expanded.Count}";
        Connections.ItemsSource=graph.Wires.Select(Describe).ToArray();
    }
}
