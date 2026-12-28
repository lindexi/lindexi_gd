using System.IO;
using System.Windows;
using System.Windows.Media;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GraphStudio.Tests;

[TestClass]
public sealed class GraphStudioTests
{
    [DataTestMethod]
    [DataRow("Z", "AA")]
    [DataRow("z", "aa")]
    [DataRow("ZZ", "AAA")]
    [DataRow("009", "010")]
    [DataRow("999", "1000")]
    [DataRow("a1", "a2")]
    [DataRow("node09", "node10")]
    [DataRow("-09", "-10")]
    public void NamingCarriesAndPreservesPrefix(string start, string next)
    {
        var graph = new GraphDocument();
        graph.RestartNaming(start);
        graph.AddVertex(new());

        Assert.AreEqual(next, graph.AddVertex(new()).Text);
    }

    [DataTestMethod]
    [DataRow("")]
    [DataRow("Aa")]
    [DataRow("a-hello")]
    public void InvalidNamingDoesNotApply(string start)
    {
        var graph = new GraphDocument();
        graph.AddVertex(new());
        graph.RestartNaming(start);

        Assert.AreEqual("B", graph.AddVertex(new()).Text);
    }

    [TestMethod]
    public void EditingLabelsAndDisablingNamesDoNotConsumeSequence()
    {
        var graph = new GraphDocument();
        var first = graph.AddVertex(new());
        graph.Replace(first with { Text = "custom" });
        graph.EnableNaming(false);
        graph.AddVertex(new());
        graph.EnableNaming(true);

        Assert.AreEqual("B", graph.AddVertex(new()).Text);
    }

    [TestMethod]
    public void RestartResetsProgress()
    {
        var graph = new GraphDocument();
        graph.AddVertex(new());
        graph.RestartNaming("a9");

        Assert.AreEqual("a9", graph.AddVertex(new()).Text);
    }

    [TestMethod]
    public void GraphAllowsParallelAndReverseEdges()
    {
        var graph = new GraphDocument();
        var a = graph.AddVertex(new());
        var b = graph.AddVertex(new(100, 0));

        graph.AddEdge(a.Id, b.Id, true);
        graph.AddEdge(a.Id, b.Id, false);
        graph.AddEdge(b.Id, a.Id, true);

        Assert.AreEqual(3, graph.Edges.Count);
    }

    [TestMethod]
    public void GraphRejectsMissingEndpointsAndLoops()
    {
        var graph = new GraphDocument();
        var a = graph.AddVertex(new());

        graph.AddEdge(a.Id, a.Id, false);
        graph.AddEdge(a.Id, Guid.NewGuid(), true);

        Assert.AreEqual(0, graph.Edges.Count);
    }

    [TestMethod]
    public void DeletingVertexRemovesOnlyIncidentEdges()
    {
        var graph = new GraphDocument();
        var a = graph.AddVertex(new());
        var b = graph.AddVertex(new(80, 0));
        var c = graph.AddVertex(new(160, 0));
        graph.AddEdge(a.Id, b.Id, false);
        graph.AddEdge(c.Id, a.Id, true);
        var remaining = graph.AddEdge(b.Id, c.Id, true);

        graph.Delete([a.Id]);

        CollectionAssert.AreEqual(new[] { remaining }, graph.Edges.Values.ToArray());
    }

    [TestMethod]
    public void ZoomKeepsWorldPointUnderPointerAfterPan()
    {
        var view = new Viewport();
        var size = new Size(800, 600);
        var anchor = new Point(247.5, 400.25);
        view.Pan(new Vector(67, -160), size);
        var world = view.ToWorld(anchor);

        view.Zoom(anchor, 7, size);

        Assert.IsTrue((view.ToScreen(world) - anchor).Length < 1e-10);
    }

    [TestMethod]
    public void UnrepresentableZoomLeavesViewUnchanged()
    {
        var view = new Viewport();
        var initial = view.Matrix;

        view.Zoom(new(4, 5), 10000, new(800, 600));

        Assert.AreEqual(initial, view.Matrix);
    }

    [TestMethod]
    public void BoxIntersectsEdgeWithBothEndpointsOutside()
    {
        var graph = new GraphDocument();
        var a = graph.AddVertex(new(0, 0));
        var b = graph.AddVertex(new(200, 0));
        var box = new RectangleGeometry(new Rect(90, -10, 20, 20));
        var path = GraphGeometry.Route(a, b, false, false, 2, 0);

        Assert.IsTrue(GraphGeometry.Intersects(path.Line.GetWidenedPathGeometry(new Pen(Brushes.Black, 2)), box));
    }

    [TestMethod]
    public void BoxIntersectsVertexWithoutContainingCenter()
    {
        var graph = new GraphDocument();
        var vertex = graph.AddVertex(new());
        var box = new RectangleGeometry(new Rect(20, -3, 8, 6));

        Assert.IsTrue(GraphGeometry.Intersects(GraphGeometry.Outline(vertex), box));
    }

    [TestMethod]
    public void DocumentRoundTripPreservesStylesAndReferences()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.graphstudio");
        var source = new DocumentSession();
        source.Document.RestartNaming("node09");
        var a = source.Document.AddVertex(new(12, 30)) with { Fill = 0xAACCAABB, FontSize = 24, HasBorder = false };
        source.Document.Replace(a);
        var b = source.Document.AddVertex(new(-16, 193));
        var edge = source.Document.AddEdge(b.Id, a.Id, true)! with { Text = "edge", Width = 6.5 };
        source.Document.Replace(edge);
        source.Save(path);
        var copy = new DocumentSession();

        copy.Open(path);

        CollectionAssert.AreEqual(new object[] { a, b, edge, "node11" }, new object[] {
            copy.Document.Vertices[a.Id], copy.Document.Vertices[b.Id], copy.Document.Edges[edge.Id], copy.Document.AddVertex(new()).Text });
    }

    [TestMethod]
    public void OpeningInvalidReferencesLeavesCurrentSessionUntouched()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.graphstudio");
        var session = new DocumentSession();
        session.Document.AddVertex(new());
        var original = session.Document;
        session.Commit();
        File.WriteAllText(path, $$"""
            {"version":1,"naming":{"enabled":true,"start":"A","index":"0"},"vertices":[],
             "edges":[{"id":"{{Guid.NewGuid()}}","from":"{{Guid.NewGuid()}}","to":"{{Guid.NewGuid()}}",
             "directed":true,"text":"","fontSize":12,"color":0,"width":2}]}
            """);

        Assert.ThrowsException<InvalidDataException>(() => session.Open(path));

        Assert.AreEqual((original, (string?)null, true), (session.Document, session.Path, session.IsDirty));
    }

    [TestMethod]
    public void SaveFailureLeavesExistingFileAndDirtyFlagUntouched()
    {
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.graphstudio");
        File.WriteAllText(path, "previous");
        using var locked = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var session = new DocumentSession();
        session.Document.AddVertex(new());
        session.Commit();

        Assert.ThrowsException<UnauthorizedAccessException>(() => session.Save(path));

        Assert.AreEqual(("previous", true, (string?)null), (File.ReadAllText(path), session.IsDirty, session.Path));
    }
}
