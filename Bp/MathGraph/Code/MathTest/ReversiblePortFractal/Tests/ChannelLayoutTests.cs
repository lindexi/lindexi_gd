using MathGraph.ReversiblePortFractal.Lib;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MathGraph.ReversiblePortFractal.Tests;

[TestClass]
public sealed class ChannelLayoutTests
{
    [TestMethod]
    [DataRow(10, 5, "root/2.0", "")]
    [DataRow(10, 5, "root/1.0", "")]
    [DataRow(2, 3, "", "")]
    [DataRow(2, 3, "root/C", "root/C/A")]
    [DataRow(3, 5, "root/1.1", "root/1.1/1.2")]
    public void RoutesFollowRealPortsAndOnlyCrossOwningSlots(int n, int layers, string expansion, string nested)
    {
        var graph = CreateGraph(n, layers, expansion, nested);
        Edge[] expected = graph.Edges.ToArray();
        var vertices = graph.Vertices.Values.ToArray();

        var layout = new ChannelLayout(graph);

        CollectionAssert.AreEqual(expected, layout.Routes.Select(route => route.Edge).ToArray());
        CollectionAssert.AreEqual(expected, graph.Edges.ToArray());
        CollectionAssert.AreEqual(vertices, graph.Vertices.Values.ToArray());
        CollectionAssert.AreEquivalent(graph.Vertices.Keys.ToArray(), layout.Nodes.Keys.ToArray());
        foreach (var route in layout.Routes)
        {
            var (edge, start, from, to, end, _) = route;
            LayoutPoint[] points = [start, from, to, end];
            Assert.IsTrue(start.X < from.X && from.X < to.X && to.X < end.X, $"Non-monotone: {edge}");
            Assert.AreEqual(start.Y, from.Y);
            Assert.AreEqual(to.Y, end.Y);
            AssertContact(layout.Nodes[edge.Source.Vertex], start, false);
            AssertContact(layout.Nodes[edge.Target.Vertex], end, true);
            foreach (var (module, box) in layout.Containers)
            {
                bool hasSource = InsideModule(edge.Source, module);
                bool hasTarget = InsideModule(edge.Target, module);
                if (!hasSource && !hasTarget)
                    Assert.IsFalse(Intersects(points, box), $"{edge} crosses unrelated {module.Path}");
                else if (hasSource != hasTarget)
                {
                    Assert.IsTrue(hasSource
                        ? start.X < box.Right && from.X >= box.Right && start.Y > box.Y && start.Y < box.Bottom
                        : to.X <= box.X && end.X > box.X && end.Y > box.Y && end.Y < box.Bottom,
                        $"{edge} misses portal of {module.Path}");
                    Assert.IsTrue(hasSource ? module.Boundary.Outputs.Contains(edge.Source) : module.Boundary.Inputs.Contains(edge.Target));
                }
            }
            foreach (var (path, center) in layout.Nodes)
            {
                if (path == edge.Source.Vertex || path == edge.Target.Vertex) continue;
                const double radius = ChannelLayout.NodeRadius;
                var nodeBox = new LayoutBox(center.X - radius, center.Y - radius, 2 * radius, 2 * radius);
                Assert.IsFalse(Intersects(points, nodeBox), $"{edge} crosses unrelated node {path}");
            }
        }
    }

    [TestMethod]
    [DataRow(10, 5, "root/2.0", "")]
    [DataRow(10, 5, "root/1.0", "")]
    [DataRow(2, 3, "root/C", "root/C/A")]
    public void PlacementKeepsTemplateColumnsAndSlotOrder(int n, int layers, string expansion, string nested)
    {
        var graph = CreateGraph(n, layers, expansion, nested);
        var layout = new ChannelLayout(graph);
        var boxes = layout.Containers.ToDictionary(item => item.Module.Path, item => item.Box);
        LayoutBox Box(string path) => boxes.TryGetValue(path, out var box) ? box :
            new LayoutBox(layout.Nodes[path].X, layout.Nodes[path].Y, 0, 0);

        foreach (var module in graph.Modules.Values)
        {
            double previousRight = double.NegativeInfinity;
            foreach (var column in module.Columns)
            {
                double previousBottom = double.NegativeInfinity;
                foreach (string path in column)
                {
                    var box = Box(path);
                    Assert.IsTrue(box.X > previousRight && box.Y > previousBottom, path);
                    previousBottom = box.Bottom;
                }
                previousRight = column.Max(path => Box(path).Right);
            }
        }
    }

    [TestMethod]
    [DataRow("root/2.0")]
    [DataRow("root/1.0")]
    public void ContactsFollowActualPortIndexAtEachVertex(string expandedSlot)
    {
        var layout = new ChannelLayout(CreateGraph(10, 5, expandedSlot, ""));
        var inputContacts = layout.Routes.Select(route => (Port: route.Edge.Target, Contact: route.End, Input: true));
        var outputContacts = layout.Routes.Select(route => (Port: route.Edge.Source, Contact: route.Start, Input: false));

        foreach (var group in inputContacts.Concat(outputContacts).GroupBy(item => (item.Port.Vertex, item.Input)))
        {
            var contacts = group.OrderBy(item => item.Contact.Y).ToArray();
            CollectionAssert.AreEqual(Enumerable.Range(0, contacts.Length).ToArray(), contacts.Select(item => item.Port.Index).ToArray());
            Assert.AreEqual(contacts.Length, contacts.Select(item => item.Contact.Y).Distinct().Count());
        }
    }

    [TestMethod]
    public void DenseChannelsUseMoreWidthThanSparseChannels()
    {
        var layout = new ChannelLayout(CreateGraph(10, 5, "root/2.0", ""));
        var dense = layout.Routes.Single(route => route.Edge.Source.Vertex == "root/1.1" && route.Edge.Target.Vertex == "root/2.1");
        var sparse = layout.Routes.Single(route => route.Edge.Source.Vertex == "root/2.1" && route.Edge.Target.Vertex == "root/3.1");

        Assert.IsTrue(dense.ChannelEnd.X - dense.ChannelStart.X > sparse.ChannelEnd.X - sparse.ChannelStart.X);
    }

    [TestMethod]
    public void ExpansionOrderDoesNotChangeRoutes()
    {
        var graph = CreateGraph(3, 5, "root/1.1", "root/1.1/1.2");
        graph.Expand("root/2.2");
        var reordered = CreateGraph(3, 5, "root/2.2", "");
        reordered.Expand("root/1.1");
        reordered.Expand("root/1.1/1.2");

        CollectionAssert.AreEqual(new ChannelLayout(graph).Routes.ToArray(), new ChannelLayout(reordered).Routes.ToArray());
    }

    private static ReversibleGraph CreateGraph(int n, int layers, string expansion, string nested)
    {
        var graph = new ReversibleGraph(n, layers);
        if (expansion.Length > 0) graph.Expand(expansion);
        if (nested.Length > 0) graph.Expand(nested);
        return graph;
    }

    private static bool InsideModule(Port port, Module module) => port.Vertex.StartsWith(module.Path + "/", StringComparison.Ordinal);

    private static void AssertContact(LayoutPoint center, LayoutPoint contact, bool input)
    {
        double dx = contact.X - center.X;
        double dy = contact.Y - center.Y;
        Assert.AreEqual(ChannelLayout.NodeRadius, Math.Sqrt(dx * dx + dy * dy), 0.000001);
        Assert.IsTrue(input ? dx < 0 : dx > 0);
    }

    private static bool Intersects(LayoutPoint[] points, LayoutBox box)
    {
        for (int i = 1; i < points.Length; i++)
        {
            var a = points[i - 1];
            var b = points[i];
            double left = Math.Max(a.X, box.X);
            double right = Math.Min(b.X, box.Right);
            if (left > right) continue;
            double YAt(double x) => a.Y + (b.Y - a.Y) * (x - a.X) / (b.X - a.X);
            double y1 = YAt(left);
            double y2 = YAt(right);
            if (Math.Max(y1, y2) >= box.Y && Math.Min(y1, y2) <= box.Bottom) return true;
        }
        return false;
    }
}
