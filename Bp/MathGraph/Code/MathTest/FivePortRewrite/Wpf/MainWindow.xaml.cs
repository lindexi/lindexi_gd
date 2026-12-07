using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using PathShape = System.Windows.Shapes.Path;

namespace FivePortRewrite.Demo;

public partial class MainWindow : Window
{
    private FiveGraph graph = new();
    private readonly List<string> history = [];
    private sealed record Box(string Id,double Width,double Height,List<(Box Child,double X,double Y)> Children);
    public MainWindow() { InitializeComponent(); Draw(); }
    private void ResetClick(object sender,RoutedEventArgs e) { graph=new(); history.Clear(); Draw(); }
    private void ParentClick(object sender,RoutedEventArgs e) { if(history.Count>0) CloseModule(history[^1]); }
    private void CloseModule(string id) { graph.Collapse(id); history.RemoveAll(p=>p==id || p.StartsWith(id+"/",StringComparison.Ordinal)); Draw(); }
    private void Draw()
    {
        Paper.Children.Clear(); var expanded=graph.Modules.ToHashSet();
        Box Measure(string id)
        {
            if(id!="" && !expanded.Contains(id)) return new(id,82,44,[]);
            bool forward=id=="" || graph.IsForward(id);
            string[] columns=forward ? ["AB","CD","E"] : ["E","CD","AB"];
            var groups=columns.Select(c=>c.Select(n=>Measure(id=="" ? n.ToString() : id+"/"+n)).ToArray()).ToArray();
            double H(Box[] group)=>group.Sum(b=>b.Height)+(group.Length-1)*38;
            double height=groups.Max(H)+56,x=18;
            var kids=new List<(Box,double,double)>();
            foreach(var group in groups)
            {
                double w=group.Max(b=>b.Width), y=34+(height-56-H(group))/2;
                foreach(var b in group){kids.Add((b,x+(w-b.Width)/2,y));y+=b.Height+38;} x+=w+70;
            }
            return new(id,x-70+18,height,kids);
        }
        var root=Measure(""); var rects=new Dictionary<string,Rect>();
        void Place(UIElement el,double x,double y){Canvas.SetLeft(el,x);Canvas.SetTop(el,y);Paper.Children.Add(el);}
        void Layout(Box b,double x,double y)
        {
            if(b.Children.Count==0){rects[b.Id]=new(x,y,b.Width,b.Height);return;}
            if(b.Id!=""){
                Place(new Rectangle { Width=b.Width,Height=b.Height,Stroke=Brushes.SteelBlue,StrokeDashArray=new(){4,3}},x,y);
                Place(new TextBlock {Text=b.Id+(graph.IsForward(b.Id)?"　正向":"　反向"),Foreground=Brushes.Navy},x+5,y+2);
            }
            foreach(var (child,dx,dy) in b.Children) Layout(child,x+dx,y+dy);
        }
        Layout(root,145,30);
        rects["S0"]=new(10,30+root.Height*.22,68,40);rects["S1"]=new(10,30+root.Height*.66,68,40);
        rects["T"]=new(205+root.Width,30+root.Height*.5-20,68,40);
        Paper.Width=root.Width+295;Paper.Height=root.Height+68;
        var incoming=graph.Edges.ToLookup(e=>e.Target.Node);var outgoing=graph.Edges.ToLookup(e=>e.Source.Node);
        Point Pin(Port p,bool input){var r=rects[p.Node];int n=input?incoming[p.Node].Count():outgoing[p.Node].Count();return new(input?r.Left:r.Right,r.Top+r.Height*(p.Slot+1)/(n+1));}
        foreach(var e in graph.Edges){var a=Pin(e.Source,false);var b=Pin(e.Target,true);double mid=(a.X+b.X)/2;
            var geo=new StreamGeometry();using(var ctx=geo.Open()){ctx.BeginFigure(a,false,false);ctx.BezierTo(new(mid,a.Y),new(mid,b.Y),b,true,false);}
            string label=$"{e.Source.Node}:{e.Source.Slot} → {e.Target.Node}:{e.Target.Slot}";
            Paper.Children.Add(new PathShape {Data=geo,Stroke=Brushes.SlateGray,StrokeThickness=1.6,ToolTip=label});
            Paper.Children.Add(new Polygon {Points=new(){b,new(b.X-8,b.Y-3.5),new(b.X-8,b.Y+3.5)},Fill=Brushes.SlateGray});
        }
        foreach(var (id,r) in rects){bool external=id is "S0" or "S1" or "T";
            var node=new Border {Width=r.Width,Height=r.Height,BorderBrush=Brushes.DimGray,BorderThickness=new(1),CornerRadius=new(6),Background=external?Brushes.LightBlue:graph.IsForward(id)?Brushes.PaleGreen:Brushes.Moccasin,ToolTip=id,
                Child=new TextBlock{HorizontalAlignment=HorizontalAlignment.Center,VerticalAlignment=VerticalAlignment.Center,Text=external?id:$"{id.Split('/')[^1]}　{incoming[id].Count()}→{outgoing[id].Count()}"}};
            if(!external){node.MouseLeftButtonDown+=(_,e)=>{graph.Expand(id);history.Add(id);Draw();e.Handled=true;};node.MouseRightButtonDown+=(_,e)=>{int i=id.LastIndexOf('/');if(i>=0)CloseModule(id[..i]);e.Handled=true;};}Place(node,r.X,r.Y);
        }
        Summary.Text=$"真实点 {graph.Leaves.Count()}　边 {graph.Edges.Count}　模块 {expanded.Count}";
        Ledger.ItemsSource=graph.Edges.Select(e=>$"{e.Source.Node}:{e.Source.Slot} → {e.Target.Node}:{e.Target.Slot}").ToArray();
    }
}
