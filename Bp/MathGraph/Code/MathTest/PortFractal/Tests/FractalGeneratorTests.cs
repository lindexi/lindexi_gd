using MathGraph.PortFractal.Lib;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MathGraph.PortFractal.Tests;

[TestClass]
public class FractalGeneratorTests
{
    [TestMethod]
    public void BaseTemplateConnectsOutputByTargetIndexAndInputBySourceIndex()
    {
        var graph = Generate(0);
        var expected = from i in Enumerable.Range(0, 3)
                       from j in Enumerable.Range(0, 2)
                       select new DependencyEdge(new($"/0:{i}", j), new($"/1:{j}", i));

        CollectionAssert.AreEquivalent(expected.ToArray(), graph.Edges
            .Where(edge => edge.Source.VertexAddress.StartsWith('/') && edge.Target.VertexAddress.StartsWith('/'))
            .ToArray());
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public void StrictModeRejectsFourRequiredOutputsWithOnlyTwoAvailable(int depth)
    {
        bool success = FractalGenerator.TryGenerate(depth, OutputMode.StrictOneToOne,
            out var graph, out var diagnostic);

        Assert.AreEqual((false, (DependencyGraph?)null, (GenerationDiagnostic?)new StrictOutputMismatch(4, 2)),
            (success, graph, diagnostic));
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public void RootInputBroadcastsToEveryFirstLayerLeafOnTheSameIndex(int index)
    {
        var graph = Generate(0);
        var expected = new Port[] { new("/0:0", index), new("/0:1", index), new("/0:2", index) };
        var source = graph.Vertices.Single(vertex => vertex.Kind == VertexKind.ExternalSource && vertex.Index == index);

        CollectionAssert.AreEqual(expected.Concat(expected).ToArray(), graph
            .GetInputGroup(DependencyGraph.RootAddress, index)
            .Concat(graph.Edges.Where(edge => edge.Source == new Port(source.Address, index)).Select(edge => edge.Target))
            .ToArray());
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    public void RootOutputCollectsFromEveryLastLayerLeafOnTheSameIndex(int index)
    {
        var graph = Generate(0);
        var expected = new Port[] { new("/1:0", index), new("/1:1", index) };
        var terminal = graph.Vertices.Single(vertex => vertex.Kind == VertexKind.ExternalTerminal && vertex.Index == index);

        CollectionAssert.AreEqual(expected.Concat(expected).ToArray(), graph
            .GetOutputGroup(DependencyGraph.RootAddress, index)
            .Concat(graph.Edges.Where(edge => edge.Target == new Port(terminal.Address, index)).Select(edge => edge.Source))
            .ToArray());
    }

    [TestMethod]
    public void ReplacedLeavesDisappearAndOnlyTheirChildrenAreRealVertices()
    {
        var root = Generate(0);
        var graph = Generate(1);
        string[] suffixes = ["/0:0", "/0:1", "/0:2", "/1:0", "/1:1"];
        var expected = root.Vertices.Where(vertex => vertex.Kind == VertexKind.Leaf)
            .SelectMany(vertex => suffixes.Select(suffix => vertex.Address + suffix));

        CollectionAssert.AreEquivalent(expected.ToArray(), graph.Vertices
            .Where(vertex => vertex.Kind == VertexKind.Leaf).Select(vertex => vertex.Address).ToArray());
    }

    [TestMethod]
    public void ReplacingBothEndsOfAnOldEdgeProducesTheExactPortCartesianProduct()
    {
        var graph = Generate(1);
        // Old edge: /0:2 output 1 -> /1:1 input 2.
        DependencyEdge[] expected =
        [
            new(new("/0:2/1:0", 1), new("/1:1/0:0", 2)),
            new(new("/0:2/1:0", 1), new("/1:1/0:1", 2)),
            new(new("/0:2/1:0", 1), new("/1:1/0:2", 2)),
            new(new("/0:2/1:1", 1), new("/1:1/0:0", 2)),
            new(new("/0:2/1:1", 1), new("/1:1/0:1", 2)),
            new(new("/0:2/1:1", 1), new("/1:1/0:2", 2))
        ];

        CollectionAssert.AreEquivalent(expected, graph.Edges.Where(edge =>
            edge.Source.VertexAddress.StartsWith("/0:2/", StringComparison.Ordinal) &&
            edge.Target.VertexAddress.StartsWith("/1:1/", StringComparison.Ordinal)).ToArray());
    }

    [TestMethod]
    public void SecondRoundRetainsTheSameOrderedPortsAcrossNestedReplacements()
    {
        const string sourceModule = "/0:2";
        const string targetModule = "/1:1";
        var graph = Generate(2);
        string[] tails = ["/1:0", "/1:1"];
        string[] heads = ["/0:0", "/0:1", "/0:2"];
        var expected = from firstTail in tails
                       from secondTail in tails
                       from firstHead in heads
                       from secondHead in heads
                       select new DependencyEdge(new(sourceModule + firstTail + secondTail, 1),
                           new(targetModule + firstHead + secondHead, 2));
        var groups = from source in graph.GetOutputGroup(sourceModule, 1)
                     from target in graph.GetInputGroup(targetModule, 2)
                     select new DependencyEdge(source, target);
        var actual = graph.Edges.Where(edge => edge.Source.VertexAddress.StartsWith(sourceModule + "/", StringComparison.Ordinal)
            && edge.Target.VertexAddress.StartsWith(targetModule + "/", StringComparison.Ordinal));

        CollectionAssert.AreEquivalent(expected.Concat(expected).ToArray(), groups.Concat(actual).ToArray());
    }

    [TestMethod]
    [DataRow(0, 5, 19)]
    [DataRow(1, 25, 101)]
    [DataRow(2, 125, 643)]
    public void GeneratedGraphHasExpectedCounts(int depth, int leaves, int edges)
    {
        var graph = Generate(depth);

        Assert.AreEqual((depth, leaves, 5, edges), (graph.Depth,
            graph.Vertices.Count(vertex => vertex.Kind == VertexKind.Leaf),
            graph.Vertices.Count(vertex => vertex.Kind != VertexKind.Leaf), graph.Edges.Count));
    }

    [TestMethod]
    public void FirstRoundHasExpectedLayerWidths()
    {
        var graph = Generate(1);

        CollectionAssert.AreEqual(new[] { 9, 6, 6, 4 }, graph.Vertices.Where(vertex => vertex.Kind == VertexKind.Leaf)
            .GroupBy(vertex => vertex.Layer).OrderBy(group => group.Key).Select(group => group.Count()).ToArray());
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public void EverySourceTargetVertexPairIsUnique(int depth)
    {
        var graph = Generate(depth);

        Assert.AreEqual(graph.Edges.Count, graph.Edges.Select(edge => (edge.Source.VertexAddress, edge.Target.VertexAddress))
            .Distinct().Count());
    }

    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public void EveryEdgeConnectsExistingVerticesExactlyOneLayerApart(int depth)
    {
        var graph = Generate(depth);
        var vertices = graph.Vertices.ToDictionary(vertex => vertex.Address);

        Assert.IsTrue(graph.Edges.All(edge =>
            vertices[edge.Target.VertexAddress].Layer - vertices[edge.Source.VertexAddress].Layer == 1));
    }

    [TestMethod]
    [DataRow(VertexKind.ExternalSource)]
    [DataRow(VertexKind.ExternalTerminal)]
    public void BoundaryVertexIdentitiesDoNotChange(VertexKind kind)
    {
        var root = Generate(0);
        var graph = Generate(2);

        CollectionAssert.AreEqual(root.Vertices.Where(vertex => vertex.Kind == kind).Select(vertex => vertex.Address).ToArray(),
            graph.Vertices.Where(vertex => vertex.Kind == kind).Select(vertex => vertex.Address).ToArray());
    }

    [TestMethod]
    public void ActualDegreeCanExceedTheLogicalPortCounts()
    {
        const string leaf = "/0:2/1:1";
        var graph = Generate(1);
        var incoming = graph.Edges.Where(edge => edge.Target.VertexAddress == leaf).ToArray();
        var outgoing = graph.Edges.Where(edge => edge.Source.VertexAddress == leaf).ToArray();

        Assert.AreEqual((3, 6, 3, 2), (incoming.Length, outgoing.Length,
            incoming.Select(edge => edge.Target.Index).Distinct().Count(),
            outgoing.Select(edge => edge.Source.Index).Distinct().Count()));
    }

    [TestMethod]
    [DataRow(124, 643)]
    [DataRow(125, 642)]
    public void InsufficientBudgetRefusesTheFullGraphWithoutReturningAPartialGraph(int leaves, int edges)
    {
        var budget = new GraphBudget(leaves, edges);
        bool success = FractalGenerator.TryGenerate(2, OutputMode.CollectByIndex, out var graph, out var diagnostic, budget);

        Assert.AreEqual((false, (DependencyGraph?)null, (GenerationDiagnostic?)new BudgetExceeded(2, 125, 643, budget)),
            (success, graph, diagnostic));
    }

    [TestMethod]
    public void ExactBudgetAcceptsTheFullGraph()
    {
        bool success = FractalGenerator.TryGenerate(2, OutputMode.CollectByIndex, out var graph, out var diagnostic,
            new GraphBudget(125, 643));

        Assert.AreEqual((true, (int?)2, (GenerationDiagnostic?)null), (success, graph?.Depth, diagnostic));
    }

    private static DependencyGraph Generate(int depth) =>
        FractalGenerator.TryGenerate(depth, OutputMode.CollectByIndex, out var graph, out _)
            ? graph
            : throw new InvalidOperationException();
}
