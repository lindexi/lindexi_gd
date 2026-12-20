using MathGraph.OddNodeFractal.Wpf.Model;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using FiveNodeGraph = MathGraph.FiveNodeFractal.Wpf.Model.FiveNodeGraph;
using Prototype = MathGraph.FiveNodeFractal.Wpf.Model.Prototype;

namespace MathGraph.OddNodeFractal.Wpf.Tests;

[TestClass]
public class OddGraphTests
{
    [DataTestMethod]
    [DataRow(3)]
    [DataRow(5)]
    [DataRow(7)]
    [DataRow(9)]
    [DataRow(101)]
    public void InitialVerticesContainExactlyTheRequestedRealNodesAndThreeBoundaryNodes(int nodeCount)
    {
        var graph = new OddGraph(nodeCount);
        var expected = new Vertex[] { new("S0", true), new("S1", true), new("T", true) }
            .Concat(Enumerable.Range(0, nodeCount).Select(i => new Vertex($"root/{i}", false)));

        CollectionAssert.AreEquivalent(expected.ToArray(), graph.Vertices.ToArray());
    }

    [DataTestMethod]
    [DataRow(3, 6)]
    [DataRow(5, 9)]
    [DataRow(7, 12)]
    [DataRow(9, 15)]
    [DataRow(101, 153)]
    public void InitialEdgeCountMatchesSize(int nodeCount, int edgeCount) =>
        Assert.AreEqual(edgeCount, new OddGraph(nodeCount).Edges.Count);

    [DataTestMethod]
    [DataRow(3, "0>1,0>2,1>2")]
    [DataRow(7, "0>2,0>3,1>2,1>3,2>4,3>5,4>5,4>6,5>6")]
    [DataRow(9, "0>2,0>3,1>2,1>3,2>4,3>5,4>5,4>6,5>7,6>7,6>8,7>8")]
    public void InitialInternalAdjacencyMatchesTemplate(int nodeCount, string expected)
    {
        var graph = new OddGraph(nodeCount);
        var internalEdges = graph.Edges.Where(e => e.Source.VertexId.StartsWith("root/", StringComparison.Ordinal)
            && e.Target.VertexId.StartsWith("root/", StringComparison.Ordinal));

        CollectionAssert.AreEquivalent(expected.Split(','), internalEdges
            .Select(e => $"{e.Source.VertexId[5..]}>{e.Target.VertexId[5..]}").ToArray());
    }

    [TestMethod]
    public void FiveNodeRootMatchesFullCrossPrototypeAdjacency()
    {
        var odd = new OddGraph(5);
        var five = new FiveNodeGraph(Prototype.FullCross);
        const string names = "ABCDE";

        static string Rename(string id) => id.StartsWith("root/", StringComparison.Ordinal)
            ? $"root/{names.IndexOf(id[5])}"
            : id;

        CollectionAssert.AreEquivalent(five.Edges.Select(e => $"{Rename(e.Source.VertexId)}>{Rename(e.Target.VertexId)}").ToArray(),
            odd.Edges.Select(e => $"{e.Source.VertexId}>{e.Target.VertexId}").ToArray());
    }

    [DataTestMethod]
    [DataRow(int.MinValue)]
    [DataRow(-3)]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(4)]
    [DataRow(100)]
    public void ConstructorRejectsUnsupportedSizes(int nodeCount) =>
        Assert.AreEqual("nodeCount", Assert.ThrowsException<ArgumentOutOfRangeException>(() => new OddGraph(nodeCount)).ParamName);

    [TestMethod]
    public void ExpandRejectsNullPath() =>
        Assert.AreEqual("path", Assert.ThrowsException<ArgumentNullException>(() => new OddGraph(5).Expand(null!)).ParamName);

    [TestMethod]
    public void CollapseRejectsNullPath() =>
        Assert.AreEqual("path", Assert.ThrowsException<ArgumentNullException>(() => new OddGraph(5).Collapse(null!)).ParamName);

    [TestMethod]
    public void GetDegreeRejectsNullPath() =>
        Assert.AreEqual("path", Assert.ThrowsException<ArgumentNullException>(() => new OddGraph(5).GetDegree(null!)).ParamName);

    [DataTestMethod]
    [DataRow("")]
    [DataRow("root")]
    [DataRow("root/5")]
    [DataRow("root/0/0")]
    [DataRow("S0")]
    [DataRow("S1")]
    [DataRow("T")]
    public void ExpandRejectsPathsThatAreNotRealLeaves(string path) =>
        Assert.AreEqual("path", Assert.ThrowsException<ArgumentException>(() => new OddGraph(5).Expand(path)).ParamName);

    [DataTestMethod]
    [DataRow("")]
    [DataRow("root")]
    [DataRow("root/5")]
    [DataRow("root/0")]
    [DataRow("T")]
    public void CollapseRejectsPathsThatAreNotExpanded(string path) =>
        Assert.AreEqual("path", Assert.ThrowsException<ArgumentException>(() => new OddGraph(5).Collapse(path)).ParamName);

    [TestMethod]
    public void ExpandingAnExpandedContainerIsRejectedWithoutChangingTheGraph()
    {
        var graph = new OddGraph(5);
        graph.Expand("root/0");
        var expected = Snapshot(graph);

        Assert.ThrowsException<ArgumentException>(() => graph.Expand("root/0"));

        CollectionAssert.AreEquivalent(expected, Snapshot(graph));
    }

    [TestMethod]
    public void ExpandedContainerHasNoLeafDegree()
    {
        var graph = new OddGraph(5);
        graph.Expand("root/0");

        Assert.AreEqual("path", Assert.ThrowsException<ArgumentException>(() => graph.GetDegree("root/0")).ParamName);
    }

    [TestMethod]
    public void ForwardExpansionKeepsBothIncomingPortsDistinct()
    {
        var graph = new OddGraph(5);
        graph.Expand("root/2");

        CollectionAssert.AreEquivalent(new[]
        {
            "root/0:0>root/2/0:0", "root/1:0>root/2/1:0", "root/2/4:0>root/4:0",
            "root/2/0:0>root/2/2:0", "root/2/0:1>root/2/3:0",
            "root/2/1:0>root/2/2:1", "root/2/1:1>root/2/3:1",
            "root/2/2:0>root/2/4:0", "root/2/3:0>root/2/4:1",
        }, ConnectionsTouching(graph, "root/2"));
    }

    [TestMethod]
    public void ReverseExpansionSwapsInternalEdgeEndpointsAndKeepsOutputOrder()
    {
        var graph = new OddGraph(5);
        graph.Expand("root/0");

        CollectionAssert.AreEquivalent(new[]
        {
            "S0:0>root/0/4:0", "root/0/0:0>root/2:0", "root/0/1:0>root/3:0",
            "root/0/2:0>root/0/0:0", "root/0/3:0>root/0/0:1",
            "root/0/2:1>root/0/1:0", "root/0/3:1>root/0/1:1",
            "root/0/4:0>root/0/2:0", "root/0/4:1>root/0/3:0",
        }, ConnectionsTouching(graph, "root/0"));
    }

    [TestMethod]
    public void ThreeNodeForwardExpansionUsesSecondInputOnPortOne()
    {
        var graph = new OddGraph(3);
        graph.Expand("root/1");

        CollectionAssert.AreEquivalent(new[]
        {
            "root/0:0>root/1/0:0", "S1:0>root/1/1:1", "root/1/2:0>root/2:1",
            "root/1/0:0>root/1/1:0", "root/1/0:1>root/1/2:0", "root/1/1:0>root/1/2:1",
        }, ConnectionsTouching(graph, "root/1"));
    }

    [TestMethod]
    public void ThreeNodeReverseExpansionUsesSecondOutputOnPortOne()
    {
        var graph = new OddGraph(3);
        graph.Expand("root/0");

        CollectionAssert.AreEquivalent(new[]
        {
            "S0:0>root/0/2:0", "root/0/0:0>root/1:0", "root/0/1:1>root/2:0",
            "root/0/1:0>root/0/0:0", "root/0/2:0>root/0/0:1", "root/0/2:1>root/0/1:0",
        }, ConnectionsTouching(graph, "root/0"));
    }

    [DataTestMethod]
    [DataRow(3, 3)]
    [DataRow(5, 6)]
    [DataRow(7, 9)]
    [DataRow(9, 12)]
    [DataRow(101, 150)]
    public void ExpandingBothOrientationsAddsExactlyTheInternalTemplateEdges(int nodeCount, int internalEdgeCount)
    {
        var graph = new OddGraph(nodeCount);
        int initial = graph.Edges.Count;

        graph.Expand("root/0");
        graph.Expand($"root/{nodeCount - 1}");

        Assert.AreEqual(initial + 2 * internalEdgeCount, graph.Edges.Count);
    }

    [DataTestMethod]
    [DataRow(3)]
    [DataRow(5)]
    [DataRow(7)]
    [DataRow(9)]
    [DataRow(101)]
    public void ExpansionReplacesARealLeafWithExactlyOneTemplateOfRealLeaves(int nodeCount)
    {
        var graph = new OddGraph(nodeCount);
        graph.Expand("root/0");
        var expected = Enumerable.Range(1, nodeCount - 1).Select(i => $"root/{i}")
            .Concat(Enumerable.Range(0, nodeCount).Select(i => $"root/0/{i}"));

        CollectionAssert.AreEquivalent(expected.ToArray(), graph.Vertices.Where(v => !v.IsBoundary).Select(v => v.Id).ToArray());
    }

    [DataTestMethod]
    [DataRow(3)]
    [DataRow(5)]
    [DataRow(7)]
    [DataRow(9)]
    [DataRow(101)]
    public void NestedExpansionsKeepEveryInputPortConnectedExactlyOnce(int nodeCount)
    {
        var graph = ExpandAdjacentBranches(nodeCount);
        var expected = graph.Vertices.SelectMany(v => Enumerable.Range(0, graph.GetDegree(v.Id).Incoming)
            .Select(i => new Port(v.Id, i)));

        CollectionAssert.AreEquivalent(expected.ToArray(), graph.Edges.Select(e => e.Target).ToArray());
    }

    [DataTestMethod]
    [DataRow(3)]
    [DataRow(5)]
    [DataRow(7)]
    [DataRow(9)]
    [DataRow(101)]
    public void NestedExpansionsKeepEveryOutputPortConnectedExactlyOnce(int nodeCount)
    {
        var graph = ExpandAdjacentBranches(nodeCount);
        var expected = graph.Vertices.SelectMany(v => Enumerable.Range(0, graph.GetDegree(v.Id).Outgoing)
            .Select(i => new Port(v.Id, i)));

        CollectionAssert.AreEquivalent(expected.ToArray(), graph.Edges.Select(e => e.Source).ToArray());
    }

    [TestMethod]
    public void NestedExpansionResolvesBoundaryThroughMultipleContainers()
    {
        var graph = ExpandAdjacentBranches(3);

        CollectionAssert.AreEquivalent(new[]
        {
            "S0:0>root/0/2/2:0", "root/0/2/0:0>root/0/0:1", "root/0/2/1:1>root/0/1:0",
            "root/0/2/1:0>root/0/2/0:0", "root/0/2/2:0>root/0/2/0:1", "root/0/2/2:1>root/0/2/1:0",
        }, ConnectionsTouching(graph, "root/0/2"));
    }

    [TestMethod]
    public void AdjacentExpandedTemplatesPreserveBothEndpointsOfTheirSharedEdge()
    {
        var graph = ExpandAdjacentBranches(5);

        CollectionAssert.AreEquivalent(new[] { "root/0/0:0>root/2/0:0" }, graph.Edges
            .Where(e => IsAtOrBelow(e.Source.VertexId, "root/0") && IsAtOrBelow(e.Target.VertexId, "root/2"))
            .Select(Connection).ToArray());
    }

    [TestMethod]
    public void CollapsingParentPrunesDescendantsAndPreservesTheOtherBranch()
    {
        var graph = ExpandAdjacentBranches(9);
        var expected = new OddGraph(9);
        expected.Expand("root/2");

        graph.Collapse("root/0");

        CollectionAssert.AreEquivalent(Snapshot(expected), Snapshot(graph));
    }

    [TestMethod]
    public void CollapsingNestedContainerRestoresTheParentTemplate()
    {
        var graph = new OddGraph(7);
        graph.Expand("root/0");
        var expected = Snapshot(graph);
        graph.Expand("root/0/6");

        graph.Collapse("root/0/6");

        CollectionAssert.AreEquivalent(expected, Snapshot(graph));
    }

    [TestMethod]
    public void CollapsingAllExpandedBranchesRestoresTheInitialGraph()
    {
        var graph = ExpandAdjacentBranches(7);

        graph.Collapse("root/0");
        graph.Collapse("root/2");

        CollectionAssert.AreEquivalent(Snapshot(new OddGraph(7)), Snapshot(graph));
    }

    private static OddGraph ExpandAdjacentBranches(int nodeCount)
    {
        var graph = new OddGraph(nodeCount);
        graph.Expand("root/0");
        graph.Expand(nodeCount == 3 ? "root/1" : "root/2");
        graph.Expand($"root/0/{nodeCount - 1}");
        return graph;
    }

    private static string[] Snapshot(OddGraph graph) => graph.Vertices
        .Select(v => $"V:{v.Id}:{v.IsBoundary}:{graph.GetDegree(v.Id)}")
        .Concat(graph.Edges.Select(e => $"E:{Connection(e)}"))
        .Concat(graph.ExpandedPaths.Select(p => $"M:{p}")).ToArray();

    private static string[] ConnectionsTouching(OddGraph graph, string path) => graph.Edges
        .Where(e => IsAtOrBelow(e.Source.VertexId, path) || IsAtOrBelow(e.Target.VertexId, path))
        .Select(Connection).ToArray();

    private static bool IsAtOrBelow(string id, string path) => id == path || id.StartsWith(path + "/", StringComparison.Ordinal);

    private static string Connection(Edge edge) =>
        Connection(edge.Source.VertexId, edge.Source.Index, edge.Target.VertexId, edge.Target.Index);

    private static string Connection(string source, int sourceIndex, string target, int targetIndex) =>
        $"{source}:{sourceIndex}>{target}:{targetIndex}";
}
