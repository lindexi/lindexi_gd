using MathGraph.LayeredFractal.Wpf.Model;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MathGraph.LayeredFractal.Wpf.Tests;

[TestClass]
public class LayeredGraphTests
{
    [TestMethod]
    public void InitialVerticesContainElevenRealLeavesAndThreeBoundaryVertices()
    {
        Vertex[] expected =
        [
            new("S0", true), new("S1", true), new("T", true),
            new("root/A", false), new("root/B", false),
            new("root/X", false), new("root/Y", false), new("root/Z", false),
            new("root/P", false), new("root/Q", false), new("root/R", false),
            new("root/U", false), new("root/V", false), new("root/W", false),
        ];

        CollectionAssert.AreEquivalent(expected, new LayeredGraph().Vertices.ToArray());
    }

    [TestMethod]
    public void InitialEdgesMatchAllLayerTransitionsAndBoundaryPorts()
    {
        Edge[] expected =
        [
            .. ModuleEdges("root"),
            Connect("S0", 0, "root/A", 0),
            Connect("S1", 0, "root/B", 0),
            Connect("root/W", 0, "T", 0),
        ];

        CollectionAssert.AreEquivalent(expected, new LayeredGraph().Edges.ToArray());
    }

    [TestMethod]
    public void ForwardExpansionKeepsTheInternalEdgeSetAndPortIndices()
    {
        const string path = "root/Z";
        var graph = new LayeredGraph();

        graph.Expand(path);

        CollectionAssert.AreEquivalent(ModuleEdges(path), InternalEdges(graph, path));
    }

    [TestMethod]
    public void ReverseExpansionReversesEveryInternalEdgeAndPreservesPortIndices()
    {
        const string path = "root/X";
        var graph = new LayeredGraph();
        var expected = ModuleEdges(path).Select(edge => new Edge(edge.Target, edge.Source)).ToArray();

        graph.Expand(path);

        CollectionAssert.AreEquivalent(expected, InternalEdges(graph, path));
    }

    [TestMethod]
    public void ForwardExpansionMapsIncomingPortsInOrderAndKeepsTheExternalTargetPort()
    {
        var graph = new LayeredGraph();
        Edge[] expected =
        [
            Connect("root/A", 1, "root/Z/A", 0),
            Connect("root/B", 1, "root/Z/B", 0),
            Connect("root/Z/W", 0, "root/Q", 1),
        ];

        graph.Expand("root/Z");

        CollectionAssert.AreEquivalent(expected, CrossingEdges(graph, "root/Z"));
    }

    [TestMethod]
    public void ReverseExpansionMapsOutgoingPortsInOrder()
    {
        var graph = new LayeredGraph();
        Edge[] expected =
        [
            Connect("root/A", 0, "root/X/W", 0),
            Connect("root/X/A", 0, "root/P", 0),
            Connect("root/X/B", 0, "root/Q", 0),
        ];

        graph.Expand("root/X");

        CollectionAssert.AreEquivalent(expected, CrossingEdges(graph, "root/X"));
    }

    [TestMethod]
    public void NestedExpansionKeepsPortOrderAcrossForwardAndReverseContainers()
    {
        var graph = WithNestedExpansions();
        Edge[] expected =
        [
            Connect("root/X/A/U", 0, "root/X/A/W/A", 0),
            Connect("root/X/A/V", 0, "root/X/A/W/B", 0),
            Connect("root/X/A/W/W", 0, "root/P", 0),
        ];

        CollectionAssert.AreEquivalent(expected, CrossingEdges(graph, "root/X/A/W"));
    }

    [TestMethod]
    public void CollapsingIntermediateContainerRestoresItsLeafConnectionsOnly()
    {
        var graph = WithNestedExpansions();
        var expected = new LayeredGraph();
        expected.Expand("root/Z");
        expected.Expand("root/X");

        graph.Collapse("root/X/A");

        CollectionAssert.AreEquivalent(expected.Edges.ToArray(), graph.Edges.ToArray());
    }

    [TestMethod]
    public void CollapsingOuterContainerRemovesAllDescendantExpansionsButKeepsSiblingExpansion()
    {
        var graph = WithNestedExpansions();

        graph.Collapse("root/X");

        CollectionAssert.AreEquivalent(new[] { "root/Z" }, graph.ExpandedPaths.ToArray());
    }

    [TestMethod]
    public void CollapsingOuterContainerRestoresItsLeafWithoutChangingSiblingLeaves()
    {
        var graph = WithNestedExpansions();
        var expected = new LayeredGraph();
        expected.Expand("root/Z");

        graph.Collapse("root/X");

        CollectionAssert.AreEquivalent(expected.Vertices.ToArray(), graph.Vertices.ToArray());
    }

    [TestMethod]
    public void CollapsingAllExpandedBranchesRestoresTheRootEdgeSet()
    {
        var graph = WithNestedExpansions();

        graph.Collapse("root/X");
        graph.Collapse("root/Z");

        CollectionAssert.AreEquivalent(new LayeredGraph().Edges.ToArray(), graph.Edges.ToArray());
    }

    private static Edge[] ModuleEdges(string path) =>
    [
        Connect($"{path}/A", 0, $"{path}/X", 0),
        Connect($"{path}/A", 1, $"{path}/Z", 0),
        Connect($"{path}/B", 0, $"{path}/Y", 0),
        Connect($"{path}/B", 1, $"{path}/Z", 1),
        Connect($"{path}/X", 0, $"{path}/P", 0),
        Connect($"{path}/X", 1, $"{path}/Q", 0),
        Connect($"{path}/Y", 0, $"{path}/P", 1),
        Connect($"{path}/Y", 1, $"{path}/R", 0),
        Connect($"{path}/Z", 0, $"{path}/Q", 1),
        Connect($"{path}/P", 0, $"{path}/U", 0),
        Connect($"{path}/Q", 0, $"{path}/V", 0),
        Connect($"{path}/R", 0, $"{path}/U", 1),
        Connect($"{path}/R", 1, $"{path}/V", 1),
        Connect($"{path}/U", 0, $"{path}/W", 0),
        Connect($"{path}/V", 0, $"{path}/W", 1),
    ];

    private static Edge Connect(string source, int output, string target, int input) =>
        new(new(source, output), new(target, input));

    private static Edge[] InternalEdges(LayeredGraph graph, string path)
    {
        string prefix = path + "/";
        return graph.Edges.Where(edge =>
            edge.Source.VertexId.StartsWith(prefix, StringComparison.Ordinal) &&
            edge.Target.VertexId.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
    }

    private static Edge[] CrossingEdges(LayeredGraph graph, string path)
    {
        string prefix = path + "/";
        return graph.Edges.Where(edge =>
            edge.Source.VertexId.StartsWith(prefix, StringComparison.Ordinal) !=
            edge.Target.VertexId.StartsWith(prefix, StringComparison.Ordinal)).ToArray();
    }

    private static LayeredGraph WithNestedExpansions()
    {
        var graph = new LayeredGraph();
        graph.Expand("root/Z");
        graph.Expand("root/X");
        graph.Expand("root/X/A");
        graph.Expand("root/X/A/W");
        return graph;
    }
}
