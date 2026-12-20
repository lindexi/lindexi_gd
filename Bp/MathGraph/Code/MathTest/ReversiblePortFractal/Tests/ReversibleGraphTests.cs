using MathGraph.ReversiblePortFractal.Lib;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MathGraph.ReversiblePortFractal.Tests;

[TestClass]
public sealed class ReversibleGraphTests
{
    [TestMethod]
    public void DefaultGraphMatchesOriginalFivePointPorts()
    {
        var graph = new ReversibleGraph();

        Edge[] expected =
        [
            Link("root/A", 0, "root/C", 0), Link("root/A", 1, "root/D", 0),
            Link("root/B", 0, "root/C", 1), Link("root/B", 1, "root/D", 1),
            Link("root/C", 0, "root/E", 0), Link("root/D", 0, "root/E", 1),
            Link("S0", 0, "root/A", 0), Link("S1", 0, "root/B", 0), Link("root/E", 0, "T", 0)
        ];
        CollectionAssert.AreEquivalent(expected, graph.Edges.ToArray());
    }

    [TestMethod]
    public void ExpandingOneFivePointBranchUsesReversedColumnsAndPorts()
    {
        var graph = new ReversibleGraph();
        graph.Expand("root/A");

        Edge[] expected =
        [
            Link("root/A/C", 0, "root/A/A", 0), Link("root/A/D", 0, "root/A/A", 1),
            Link("root/A/C", 1, "root/A/B", 0), Link("root/A/D", 1, "root/A/B", 1),
            Link("root/A/E", 0, "root/A/C", 0), Link("root/A/E", 1, "root/A/D", 0),
            Link("S0", 0, "root/A/E", 0), Link("root/A/A", 0, "root/C", 0), Link("root/A/B", 0, "root/D", 0)
        ];
        CollectionAssert.AreEquivalent(expected, EdgesTouching(graph, "root/A"));
    }

    [TestMethod]
    [DataRow("root/2.1", false)]
    [DataRow("root/1.1", true)]
    public void ThreeByFiveReplacementUsesAllOrderedInternalEdges(string path, bool reverse)
    {
        var graph = new ReversibleGraph(3, 5);
        graph.Expand(path);

        CollectionAssert.AreEquivalent(ThreeByFive(path, reverse), graph.Edges.Where(edge =>
            IsInside(edge.Source.Vertex, path) && IsInside(edge.Target.Vertex, path)).ToArray());
    }

    [TestMethod]
    [DataRow("root/2.1", false)]
    [DataRow("root/1.1", true)]
    public void ThreeByFiveReplacementKeepsLayerWidthsInPropagationOrder(string path, bool reverse)
    {
        var graph = new ReversibleGraph(3, 5);
        graph.Expand(path);

        int[] expected = reverse ? [1, 3, 3, 3, 3] : [3, 3, 3, 3, 1];
        CollectionAssert.AreEqual(expected, graph.Modules[path].Columns.Select(column => column.Count).ToArray());
    }

    [TestMethod]
    public void ThreeByFiveRootHasThreeIndependentInputsAndOneOutput()
    {
        var graph = new ReversibleGraph(3, 5);

        Edge[] expected = [Link("S0", 0, "root/1.0", 0), Link("S1", 0, "root/1.1", 0),
            Link("S2", 0, "root/1.2", 0), Link("root/5.0", 0, "T", 0)];
        CollectionAssert.AreEquivalent(expected, graph.Edges.Where(edge => graph.Vertices[edge.Source.Vertex].IsExternal ||
            graph.Vertices[edge.Target.Vertex].IsExternal).ToArray());
    }

    [TestMethod]
    public void AdjacentExpandedSlotsConnectThroughNestedOrderedBoundaries()
    {
        var graph = BuildMixedGraph();

        Assert.IsTrue(graph.Edges.Contains(Link("root/1.1/1.2/5.0", 0, "root/2.2/1.1/5.0", 0)));
    }

    [TestMethod]
    public void ExpansionOrderDoesNotChangeRealEdges()
    {
        var graph = BuildMixedGraph();
        var reordered = new ReversibleGraph(3, 5);
        reordered.Expand("root/2.2");
        reordered.Expand("root/2.2/1.1");
        reordered.Expand("root/1.1");
        reordered.Expand("root/1.1/1.2");

        CollectionAssert.AreEquivalent(graph.Edges.ToArray(), reordered.Edges.ToArray());
    }

    [TestMethod]
    public void ExpansionLeavesUnrelatedSiblingSubtreeUnchanged()
    {
        var graph = new ReversibleGraph(3, 5);
        graph.Expand("root/3.0");
        var before = EdgesTouching(graph, "root/3.0");

        graph.Expand("root/1.1");
        graph.Expand("root/1.1/1.2");

        CollectionAssert.AreEquivalent(before, EdgesTouching(graph, "root/3.0"));
    }

    [TestMethod]
    public void EveryRealEdgeHasADistinctVertexPair()
    {
        var graph = BuildMixedGraph();

        Assert.AreEqual(graph.Edges.Count, graph.Edges.Select(edge => (edge.Source.Vertex, edge.Target.Vertex)).Distinct().Count());
    }

    [TestMethod]
    public void AllActualLeavesHaveExactlyTheAllowedIncidentPorts()
    {
        var graph = BuildMixedGraph();
        var incoming = graph.Edges.ToLookup(edge => edge.Target.Vertex, edge => edge.Target.Index);
        var outgoing = graph.Edges.ToLookup(edge => edge.Source.Vertex, edge => edge.Source.Index);
        var invalid = graph.Vertices.Values.Where(vertex => !vertex.IsExternal).Where(vertex =>
            (vertex.Degree != new Degree(3, 1) && vertex.Degree != new Degree(1, 3)) ||
            !incoming[vertex.Path].Order().SequenceEqual(Enumerable.Range(0, vertex.Degree.Incoming)) ||
            !outgoing[vertex.Path].Order().SequenceEqual(Enumerable.Range(0, vertex.Degree.Outgoing)));

        Assert.AreEqual(0, invalid.Count());
    }

    [TestMethod]
    public void ExpandedSlotsAreNotActualVertices()
    {
        var graph = BuildMixedGraph();

        Assert.AreEqual(0, graph.Modules.Keys.Intersect(graph.Vertices.Keys).Count());
    }

    [TestMethod]
    public void CollapseRestoresOriginalPortsAndRemovesDescendantModules()
    {
        var graph = BuildMixedGraph();
        var before = new ReversibleGraph(3, 5);
        before.Expand("root/2.2");
        before.Expand("root/2.2/1.1");

        graph.Collapse("root/1.1");

        CollectionAssert.AreEquivalent(before.Edges.ToArray(), graph.Edges.ToArray());
    }

    [TestMethod]
    public void CollapseLeavesOnlySiblingAndRootContainers()
    {
        var graph = BuildMixedGraph();
        graph.Collapse("root/1.1");

        CollectionAssert.AreEquivalent(new[] { "root", "root/2.2", "root/2.2/1.1" }, graph.Modules.Keys.ToArray());
    }

    [TestMethod]
    public void RepeatedReplacementCanFollowOneDeepBranch()
    {
        var graph = new ReversibleGraph();
        string path = "root/A";
        for (int i = 0; i < 80; i++)
        {
            graph.Expand(path);
            path += "/E";
        }

        Assert.IsTrue(graph.Vertices.ContainsKey(path));
    }

    [TestMethod]
    [DataRow(1, 3)]
    [DataRow(-2, 3)]
    [DataRow(2, 4)]
    [DataRow(2, 1)]
    public void InvalidDimensionsAreRejected(int n, int layers) =>
        Assert.ThrowsException<ArgumentOutOfRangeException>(() => new ReversibleGraph(n, layers));

    [TestMethod]
    [DataRow(int.MaxValue, int.MaxValue)]
    [DataRow(2, int.MaxValue)]
    [DataRow(223, 3)]
    public void OversizedGraphsAreRejectedBeforeAllocation(int n, int layers) =>
        Assert.ThrowsException<GraphBudgetException>(() => new ReversibleGraph(n, layers));

    [TestMethod]
    public void ExpansionBudgetRejectionPreservesSnapshot()
    {
        var graph = new ReversibleGraph(200, 3);
        var snapshot = graph.Edges;

        Assert.ThrowsException<GraphBudgetException>(() => graph.Expand("root/1.0"));
        Assert.AreSame(snapshot, graph.Edges);
    }

    private static ReversibleGraph BuildMixedGraph()
    {
        var graph = new ReversibleGraph(3, 5);
        graph.Expand("root/1.1");
        graph.Expand("root/2.2");
        graph.Expand("root/1.1/1.2");
        graph.Expand("root/2.2/1.1");
        return graph;
    }

    private static Edge[] EdgesTouching(ReversibleGraph graph, string path) => graph.Edges.Where(edge =>
        IsInside(edge.Source.Vertex, path) || IsInside(edge.Target.Vertex, path)).ToArray();

    private static bool IsInside(string vertex, string module) => vertex.StartsWith(module + "/", StringComparison.Ordinal);

    private static Edge Link(string from, int output, string to, int input) => new(new(from, output), new(to, input));

    private static Edge[] ThreeByFive(string path, bool reverse)
    {
        var links = from layer in new[] { 1, 3 }
                    from i in Enumerable.Range(0, 3)
                    from j in Enumerable.Range(0, 3)
                    select Link($"{path}/{layer}.{i}", j, $"{path}/{layer + 1}.{j}", i);
        var singles = Enumerable.Range(0, 3).SelectMany(i => new[]
        {
            Link($"{path}/2.{i}", 0, $"{path}/3.{i}", 0), Link($"{path}/4.{i}", 0, $"{path}/5.0", i)
        });
        return links.Concat(singles).Select(edge => reverse ? new Edge(edge.Target, edge.Source) : edge).ToArray();
    }
}
