using System.IO;
using System.Windows;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace GraphStudio.Tests;

[TestClass]
public sealed class CanvasObjectsTests
{
    [TestMethod]
    public void CollapseProjectsToOutermostClosedAncestorWithoutChangingEdges()
    {
        var graph = new GraphDocument();
        var outer = AddContainer(graph, new(200, 150), collapsed: true);
        var inner = AddContainer(graph, new(200, 150), outer.Id, true);
        var member = graph.AddVertex(new(200, 180)) with { Parent = inner.Id };
        graph.Replace(member);
        var outside = graph.AddVertex(new(500, 180));
        var edge = graph.AddEdge(member.Id, outside.Id, true)!;
        var internalEdge = graph.AddEdge(member.Id, inner.Id, false)!;
        var closed = new GraphProjection(graph);
        graph.Replace(outer with { Container = outer.Container! with { Collapsed = false } });
        var reopened = new GraphProjection(graph);

        Assert.AreEqual((outer.Id, true, inner.Id, member.Id), (closed.Endpoint(member.Id).Id,
            closed.Endpoint(internalEdge.From).Id == closed.Endpoint(internalEdge.To).Id,
            reopened.Endpoint(member.Id).Id, graph.Edges[edge.Id].From));
    }

    [TestMethod]
    public void DropUsesDeepestThenTopmostStaticContainerIndependentlyForEachRoot()
    {
        var graph = new GraphDocument();
        var older = AddContainer(graph, new(200, 150));
        var nested = AddContainer(graph, new(200, 150), older.Id);
        var sibling = AddContainer(graph, new(200, 150), older.Id);
        var separate = AddContainer(graph, new(500, 150));
        var first = graph.AddVertex(new(200, 155));
        var second = graph.AddVertex(new(500, 155));
        var moving = new Dictionary<Guid, Vertex> { [first.Id] = first, [second.Id] = second };
        var projection = new GraphProjection(graph);

        Assert.AreEqual(((Guid?)sibling.Id, (Guid?)separate.Id),
            (projection.Target(first.Position, moving), projection.Target(second.Position, moving)));
    }

    [TestMethod]
    public void SelectedAncestorIsOnlyRootAndMovingDescendantCannotReceiveIt()
    {
        var graph = new GraphDocument();
        var ancestor = AddContainer(graph, new(200, 150));
        var child = AddContainer(graph, new(200, 150), ancestor.Id);
        var nested = AddContainer(graph, new(200, 150), child.Id);
        var roots = GraphProjection.Roots(graph, [ancestor.Id, nested.Id]);
        var moving = graph.Vertices.Values.Where(v => roots.Contains(v.Id) || graph.Ancestors(v).Any(roots.Contains)).ToDictionary(v => v.Id);

        Assert.AreEqual((1, true, (Guid?)null), (roots.Count, roots.Contains(ancestor.Id), new GraphProjection(graph).Target(new(200, 155), moving)));
    }

    [DataTestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void RestoreRejectsMissingOrCyclicParents(bool cycle)
    {
        var graph = new GraphDocument();
        var a = AddContainer(graph, new(200, 150));
        var b = AddContainer(graph, new(200, 150), a.Id);
        graph.Replace(a with { Parent = cycle ? b.Id : Guid.NewGuid() });

        Assert.ThrowsException<InvalidDataException>(() => GraphDocument.Restore(graph.Snapshot()));
    }

    [TestMethod]
    public void ContainerHeaderIsPortButContentCenterIsNot()
    {
        var graph = new GraphDocument();
        var container = AddContainer(graph, new(200, 150));
        var frame = GraphGeometry.Frame(container);

        Assert.AreEqual((true, false, true), (GraphGeometry.IsPort(container, new(200, frame.Top + 10), 3),
            GraphGeometry.IsPort(container, container.Position, 3), GraphGeometry.IsPort(container, new(frame.Right, 150), 3)));
    }

    [TestMethod]
    public void RouteClipsDirectedEdgeToActualRectangularBoundary()
    {
        var graph = new GraphDocument();
        var outside = graph.AddVertex(new(30, 200));
        var container = AddContainer(graph, new(400, 200));

        var path = GraphGeometry.Route(outside, container, false, true, 2, 0);

        Assert.AreEqual(GraphGeometry.Outline(container).Bounds.Left, path.Arrow!.Bounds.Right, 1e-9);
    }

    [TestMethod]
    public void ResizeCannotIncreaseExistingIntrusionIntoMemberBounds()
    {
        var frame = new Rect(100, 100, 240, 160);
        var member = new Rect(80, 140, 130, 40);

        var resized = GraphGeometry.Resize(frame, member, 0, new(60, 50));

        Assert.AreEqual(new Rect(100, 110, 240, 150), resized);
    }

    [TestMethod]
    public void SubtreeDeletionAndIncidentEdgesUndoTogether()
    {
        var session = new DocumentSession();
        var graph = session.Document;
        var parent = AddContainer(graph, new(200, 150));
        var child = AddContainer(graph, new(200, 150), parent.Id);
        var member = graph.AddVertex(new(200, 160)) with { Parent = child.Id };
        graph.Replace(member);
        var outside = graph.AddVertex(new(500, 180));
        graph.AddEdge(member.Id, outside.Id, true);
        session.Commit();
        graph.Delete([parent.Id]);
        session.Commit();
        var deleted = (graph.Vertices.Count, graph.Edges.Count);
        session.Undo();

        Assert.AreEqual(((1, 0), 4, 1), (deleted, session.Document.Vertices.Count, session.Document.Edges.Count));
    }

    [TestMethod]
    public void CommitCoalescesIntermediateMotionAndRecognizesSavePoint()
    {
        var session = new DocumentSession();
        var vertex = session.Document.AddVertex(new(20, 30));
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.graphstudio");
        session.Save(path);
        session.Document.Replace(vertex with { X = 80 });
        session.Document.Replace(vertex with { X = 95 });
        session.Commit();
        session.Commit();
        session.Undo();
        var saved = (!session.IsDirty, session.Document.Vertices[vertex.Id].X);
        session.Redo();

        Assert.AreEqual(((true, 20d), true, 95d), (saved, session.IsDirty, session.Document.Vertices[vertex.Id].X));
    }

    [TestMethod]
    public void NewCommitDiscardsRedoAndNewDocumentClearsHistory()
    {
        var session = new DocumentSession();
        session.Document.AddVertex(new());
        session.Commit();
        session.Undo();
        session.Document.AddText(new(), "branch");
        session.Commit();
        bool canRedo = session.CanRedo;
        session.New();

        Assert.AreEqual((false, false, false), (canRedo, session.CanUndo, session.IsDirty));
    }

    [TestMethod]
    public void V1DocumentDefaultsToSolidWithoutTextOrHierarchy()
    {
        var a = Guid.NewGuid();
        var b = Guid.NewGuid();
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.graphstudio");
        File.WriteAllText(path, $$"""
            {"version":1,"naming":{"enabled":true,"start":"A","index":"2"},"vertices":[
            {"id":"{{a}}","x":0,"y":0,"text":"A","fontSize":14,"fill":0,"hasBorder":true,"border":0,"borderWidth":2},
            {"id":"{{b}}","x":200,"y":0,"text":"B","fontSize":14,"fill":0,"hasBorder":true,"border":0,"borderWidth":2}],
            "edges":[{"id":"{{Guid.NewGuid()}}","from":"{{a}}","to":"{{b}}","directed":true,"text":"","fontSize":14,"color":0,"width":2}]}
            """);
        var session = new DocumentSession();
        session.Open(path);
        var vertex = session.Document.Vertices[a];

        Assert.AreEqual((false, (Container?)null, (Guid?)null, false, 0),
            (vertex.Dashed, vertex.Container, vertex.Parent, session.Document.Edges.Values.Single().Dashed, session.Document.Texts.Count));
    }

    [TestMethod]
    public void NewFormatRetainsCollapsedHierarchyDashedStylesAndMultilineText()
    {
        var session = new DocumentSession();
        var graph = session.Document;
        var outer = AddContainer(graph, new(200, 150), collapsed: true);
        var inner = AddContainer(graph, new(210, 155), outer.Id);
        var member = graph.AddVertex(new(222, 168)) with { Parent = inner.Id, Dashed = true };
        graph.Replace(member);
        var edge = graph.AddEdge(outer.Id, member.Id, true)! with { Dashed = true };
        graph.Replace(edge);
        var text = graph.AddText(new(200, 140), "first\nsecond") with { Color = 0xFFABCDEF, FontSize = 21 };
        graph.Replace(text);
        var path = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.graphstudio");
        session.Save(path);
        session.Open(path);

        CollectionAssert.AreEqual(new object[] { outer, inner, member, edge, text, false }, new object[]
        {
            session.Document.Vertices[outer.Id], session.Document.Vertices[inner.Id], session.Document.Vertices[member.Id],
            session.Document.Edges[edge.Id], session.Document.Texts[text.Id], session.CanUndo
        });
    }

    [TestMethod]
    public void AlignmentDoesNotUseHiddenMemberEvenWhenItsCenterIsVisible()
    {
        var graph = new GraphDocument();
        var parent = AddContainer(graph, new(170, 150), collapsed: true);
        var hidden = graph.AddVertex(new(102, 150)) with { Parent = parent.Id };
        graph.Replace(hidden);
        var anchor = graph.AddVertex(new(100, 42));
        var moving = new Dictionary<Guid, Vertex> { [anchor.Id] = anchor };

        var aligned = VertexAlignment.Resolve(anchor, new(), moving, graph, new Viewport(), new(250, 250), bypass: false);

        Assert.IsNull(aligned.XReference);
    }

    private static Vertex AddContainer(GraphDocument graph, Point position, Guid? parent = null, bool collapsed = false)
    {
        var vertex = graph.AddVertex(position) with { Parent = parent, Container = new Container(240, 160, collapsed) };
        graph.Replace(vertex);
        return vertex;
    }
}
