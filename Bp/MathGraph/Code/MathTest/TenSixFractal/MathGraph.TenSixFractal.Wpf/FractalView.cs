using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;

namespace MathGraph.TenSixFractal;

public sealed class FractalView : FrameworkElement
{
    internal TenSixGraph Graph { get; private set; } = new();
    internal string Description => hover is not null && nodes.TryGetValue(hover, out var item)
        ? $"{item.Detail}　入 {lines.Count(e => e.B == hover)} / 出 {lines.Count(e => e.A == hover)}"
        : $"当前模块：{scope}　双框表示已展开的子模块；左键进入，不重复展开。";
    internal event Action? Changed;
    private sealed record Item(Point Center, string Label, string Detail, Brush Fill, bool Module, bool External);
    private sealed record Line(string A, string B);
    private readonly Dictionary<string, Item> nodes = [];
    private readonly List<Line> lines = [];
    private string scope = "root";
    private string? hover;
    private Point? drag;
    private Vector pan;
    private double zoom = 1;
    private double Scale => Math.Max(0.001, Math.Min(ActualWidth / 1000, ActualHeight / 620) * zoom);
    private static readonly Typeface Font = new("Segoe UI");

    public FractalView() { ClipToBounds = true; Refresh(); }
    internal void Reset() { Graph = new(); ShowRoot(); }
    internal void ShowRoot() { scope = "root"; Refresh(); }
    internal void CloseCurrent()
    {
        if (scope == "root") return;
        Graph.Collapse(scope);
        scope = scope[..scope.LastIndexOf('/')];
        Refresh();
    }
    private void Refresh()
    {
        nodes.Clear(); lines.Clear(); hover = null; zoom = 1; pan = default;
        var modules = Graph.Modules.ToHashSet();
        bool reversed = scope.Split('/').Count(s => s.StartsWith('R')) % 2 != 0;
        string prefix = scope + "/";
        for (int i = 0; i < TenSixGraph.Count; i++)
        {
            string name = TenSixGraph.Name(i), id = prefix + name;
            bool forward = (i < 7) != reversed;
            int row = i < 7 ? i : i - 7;
            int rows = i < 7 ? 7 : 6;
            // Keep external input/output wires outside the core, also after reversal.
            nodes[id] = new(new(forward ? 305 : 695, 310 + (row - (rows - 1) / 2.0) * 77), name, id,
                forward ? Brushes.PaleGreen : Brushes.Moccasin, modules.Contains(id), false);
        }
        string? Local(string id)
        {
            if (!id.StartsWith(prefix, StringComparison.Ordinal)) return null;
            int slash = id.IndexOf('/', prefix.Length);
            return slash < 0 ? id : id[..slash];
        }
        var input = new List<(Wire Wire, string Local)>();
        var output = new List<(Wire Wire, string Local)>();
        foreach (var w in Graph.Wires)
        {
            var a = Local(w.From.Node); var b = Local(w.To.Node);
            if (a is not null && b is not null) { if (a != b) lines.Add(new(a,b)); }
            else if (b is not null) input.Add((w,b));
            else if (a is not null) output.Add((w,a));
        }
        void Ports(List<(Wire Wire, string Local)> list, bool incoming)
        {
            for (int i = 0; i < list.Count; i++)
            {
                var (w, local) = list[i];
                var p = incoming ? w.From : w.To;
                string key = $"{(incoming ? "in" : "out")}{i}";
                string label = scope == "root" ? p.Node : (incoming ? "入" : "出") + (i + 1);
                nodes[key] = new(new(incoming ? 66 : 934, 310 + (i - (list.Count - 1) / 2.0) * 54), label,
                    $"{w.From.Node}:{w.From.Index} → {w.To.Node}:{w.To.Index}", Brushes.LightBlue, false, true);
                lines.Add(incoming ? new(key,local) : new(local,key));
            }
        }
        Ports(input,true); Ports(output,false);
        Changed?.Invoke(); InvalidateVisual();
    }
    protected override void OnRender(DrawingContext dc)
    {
        dc.DrawRectangle(Brushes.White, null, new Rect(RenderSize));
        dc.PushTransform(new TranslateTransform(ActualWidth/2 + pan.X, ActualHeight/2 + pan.Y));
        dc.PushTransform(new ScaleTransform(Scale, Scale));
        dc.PushTransform(new TranslateTransform(-500,-310));
        bool Active(Line e) => hover == e.A || hover == e.B;
        foreach (var e in lines.OrderBy(Active))
        {
            bool hot = Active(e);
            var brush = hot ? (e.B == hover ? Brushes.RoyalBlue : Brushes.Firebrick) : hover == null ? Brushes.LightSlateGray : Brushes.Gainsboro;
            var pen = new Pen(brush, hot ? 2.8 : 0.85);
            Point a = nodes[e.A].Center, b = nodes[e.B].Center;
            Vector t = b-a; t.Normalize(); Vector n = new(-t.Y,t.X);
            Point c1 = a + (b-a)/3 + n*17, c2 = b - (b-a)/3 + n*17;
            if (a.X == b.X)
            {
                // Leave the column sideways so long edges cannot pass under other nodes.
                double lane = Math.Sign(b.Y-a.Y) * (46 + Math.Abs(b.Y-a.Y)*0.26);
                c1 = new(a.X+lane,a.Y); c2 = new(b.X+lane,b.Y);
            }
            Vector start = c1-a, end = b-c2; start.Normalize(); end.Normalize();
            Point dest = b-end*23;
            var curve = new StreamGeometry();
            using (var ctx = curve.Open()) { ctx.BeginFigure(a+start*23,false,false); ctx.BezierTo(c1,c2,dest,true,false); }
            dc.DrawGeometry(null,pen,curve);
            Vector side = new(-end.Y,end.X);
            dc.DrawLine(pen,dest,dest-end*8+side*4); dc.DrawLine(pen,dest,dest-end*8-side*4);
        }
        foreach (var (id,item) in nodes)
        {
            Pen pen = new(hover == id ? Brushes.Black : Brushes.SlateGray,hover == id ? 2.5 : 1);
            dc.DrawEllipse(item.Fill,pen,item.Center,22,22);
            if (item.Module) dc.DrawEllipse(null,pen,item.Center,18,18);
            var text = new FormattedText(item.Label,CultureInfo.CurrentUICulture,FlowDirection.LeftToRight,Font,13,Brushes.Black,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            dc.DrawText(text,item.Center-new Vector(text.Width/2,text.Height/2));
        }
        dc.Pop(); dc.Pop(); dc.Pop();
    }
    private string? Hit(Point p)
    {
        Point world = new((p.X-ActualWidth/2-pan.X)/Scale+500,(p.Y-ActualHeight/2-pan.Y)/Scale+310);
        foreach (var (id,item) in nodes) if ((world-item.Center).Length <= 23) return id;
        return null;
    }
    protected override void OnMouseLeftButtonDown(MouseButtonEventArgs e)
    {
        var p = e.GetPosition(this); var id = Hit(p);
        if (id == null) { drag = p; CaptureMouse(); }
        else if (!nodes[id].External) { if (!nodes[id].Module) Graph.Expand(id); scope = id; Refresh(); }
    }
    protected override void OnMouseRightButtonDown(MouseButtonEventArgs e)
    {
        var id = Hit(e.GetPosition(this));
        if (id != null && nodes[id].Module) { Graph.Collapse(id); Refresh(); } else CloseCurrent();
    }
    protected override void OnMouseLeftButtonUp(MouseButtonEventArgs e) { drag = null; ReleaseMouseCapture(); }
    protected override void OnMouseMove(MouseEventArgs e)
    {
        var p = e.GetPosition(this);
        if (drag is Point last) { pan += p-last; drag=p; InvalidateVisual(); return; }
        var id = Hit(p); if (id == hover) return; hover = id; Changed?.Invoke(); InvalidateVisual();
    }
    protected override void OnMouseWheel(MouseWheelEventArgs e)
    {
        var p = e.GetPosition(this); var old = zoom; zoom = Math.Clamp(zoom * (e.Delta > 0 ? 1.2 : 1/1.2),0.15,12);
        Vector anchor = p-new Point(ActualWidth/2,ActualHeight/2); pan = anchor-(anchor-pan)*(zoom/old); InvalidateVisual();
    }
}
