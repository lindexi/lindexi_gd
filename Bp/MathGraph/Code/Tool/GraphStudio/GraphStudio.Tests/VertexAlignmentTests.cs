using System.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GraphStudio.Tests;

[TestClass]
public sealed class VertexAlignmentTests
{
    [TestMethod]
    public void AxesChooseNearestReferencesIndependently()
    {
        var graph = new GraphDocument();
        var anchor = graph.AddVertex(new(10, 20));
        graph.AddVertex(new(102, 104));
        var x = graph.AddVertex(new(99, 170));
        var y = graph.AddVertex(new(175, 101));

        var result = VertexAlignment.Resolve(anchor, new(90, 80), new Dictionary<Guid, Vertex> { [anchor.Id] = anchor },
            graph, new Viewport(), new(200, 200), bypass: false);

        Assert.AreEqual(new VertexAlignment.Result(new(99, 101), new(89, 81), x, y), result);
    }

    [DataTestMethod]
    [DataRow(0, 6d, true)]
    [DataRow(0, 6.125, false)]
    [DataRow(1, 5d, true)]
    [DataRow(1, 5.125, false)]
    [DataRow(-1, 7d, true)]
    public void ThresholdIsSixScreenDips(int zoomNotches, double worldDistance, bool snaps)
    {
        var graph = new GraphDocument();
        var anchor = graph.AddVertex(new(50, 50));
        var candidate = graph.AddVertex(new(50 + worldDistance, 150));
        var view = new Viewport();
        var surface = new Size(240, 240);
        view.Zoom(new Point(), zoomNotches, surface);

        var result = VertexAlignment.Resolve(anchor, new(), new Dictionary<Guid, Vertex> { [anchor.Id] = anchor },
            graph, view, surface, bypass: false);

        Assert.AreEqual(snaps ? candidate : null, result.XReference);
    }

    [TestMethod]
    public void PannedViewportExcludesCloserOffscreenReference()
    {
        var graph = new GraphDocument();
        var anchor = graph.AddVertex(new(120, 40));
        graph.AddVertex(new(130, 5));
        var visible = graph.AddVertex(new(132, 60));
        var view = new Viewport();
        var surface = new Size(100, 100);
        view.Pan(new Vector(-100, -10), surface);

        var result = VertexAlignment.Resolve(anchor, new(10, 0), new Dictionary<Guid, Vertex> { [anchor.Id] = anchor },
            graph, view, surface, bypass: false);

        Assert.AreEqual(visible, result.XReference);
    }

    [TestMethod]
    public void FreeAnchorOutsideViewportCannotSnapBackIn()
    {
        var graph = new GraphDocument();
        var anchor = graph.AddVertex(new(20, 40));
        graph.AddVertex(new(3, 42));

        var result = VertexAlignment.Resolve(anchor, new(-21, 0), new Dictionary<Guid, Vertex> { [anchor.Id] = anchor },
            graph, new Viewport(), new(100, 100), bypass: false);

        Assert.AreEqual(new VertexAlignment.Result(new(-1, 40), new(-21, 0), null, null), result);
    }

    [TestMethod]
    public void EntireMovingGroupIsExcludedAndSharesTranslation()
    {
        var graph = new GraphDocument();
        var anchor = graph.AddVertex(new(20, 40));
        var member = graph.AddVertex(new(100, 90));
        var reference = graph.AddVertex(new(104, 95));
        var moving = new Dictionary<Guid, Vertex> { [anchor.Id] = anchor, [member.Id] = member };

        var result = VertexAlignment.Resolve(anchor, new(80, 50), moving, graph, new Viewport(), new(220, 220), bypass: false);

        Assert.AreEqual((reference, reference, member.Position - anchor.Position),
            (result.XReference, result.YReference, (member.Position + result.Shift) - result.Anchor));
    }

    [TestMethod]
    public void EqualDistancesUseStableVertexIdRatherThanEnumerationOrder()
    {
        var graph = new GraphDocument();
        var anchor = graph.AddVertex(new(100, 40));
        var first = graph.AddVertex(new(98, 145)) with { Id = new Guid("00000000-0000-0000-0000-000000000002") };
        var second = graph.AddVertex(new(102, 180)) with { Id = new Guid("00000000-0000-0000-0000-000000000001") };
        graph = GraphDocument.Restore(graph.Snapshot() with { Vertices = [anchor, first, second] });

        var result = VertexAlignment.Resolve(anchor, new(), new Dictionary<Guid, Vertex> { [anchor.Id] = anchor },
            graph, new Viewport(), new(200, 200), bypass: false);

        Assert.AreEqual(second, result.XReference);
    }

    [TestMethod]
    public void AltBypassesAndRecoversAtStationaryPointerFromOriginalSnapshot()
    {
        var graph = new GraphDocument();
        var anchor = graph.AddVertex(new(20, 40));
        var reference = graph.AddVertex(new(104, 150));
        var moving = new Dictionary<Guid, Vertex> { [anchor.Id] = anchor };
        var shift = new Vector(80, 0);
        var view = new Viewport();
        var surface = new Size(200, 200);
        var snapped = VertexAlignment.Resolve(anchor, shift, moving, graph, view, surface, bypass: false);
        graph.Replace(anchor with { X = snapped.Anchor.X, Y = snapped.Anchor.Y });

        var free = VertexAlignment.Resolve(anchor, shift, moving, graph, view, surface, bypass: true);
        graph.Replace(anchor with { X = free.Anchor.X, Y = free.Anchor.Y });
        var restored = VertexAlignment.Resolve(anchor, shift, moving, graph, view, surface, bypass: false);

        Assert.AreEqual((new VertexAlignment.Result(new(100, 40), shift, null, null),
                new VertexAlignment.Result(new(104, 40), new(84, 0), reference, null)), (free, restored));
    }
}
