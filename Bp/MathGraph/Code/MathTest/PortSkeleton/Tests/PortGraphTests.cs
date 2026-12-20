using MathGraph.PortSkeleton.Lib;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MathGraph.PortSkeleton.Tests;

[TestClass]
public sealed class PortGraphTests
{
    [DataTestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    public void RootsHaveThreeLayersAndTheSameCompleteBipartiteSkeleton(int p)
    {
        var graph = new PortGraph(p);
        var root = graph.Modules[PortGraph.Root];
        string[] ports = Enumerable.Range(0, 5).Select(i => $"root/P{i}").ToArray();
        string[] cores = Enumerable.Range(0, 4).Select(k => $"root/H{k}").ToArray();
        var undirected = from port in ports from core in cores select (port, core);

        CollectionAssert.AreEqual(ports[..p], root.Layers[0].ToArray());
        CollectionAssert.AreEqual(cores, root.Layers[1].ToArray());
        CollectionAssert.AreEqual(ports[p..], root.Layers[2].ToArray());
        CollectionAssert.AreEquivalent(undirected.ToArray(), graph.Edges.Where(edge => edge.Owner == PortGraph.Root)
            .Select(edge => edge.Source.Vertex.Contains("/P") ? (edge.Source.Vertex, edge.Target.Vertex)
                : (edge.Target.Vertex, edge.Source.Vertex)).ToArray());
    }

    [DataTestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(3)]
    [DataRow(4)]
    public void RootUsesExactOrderedInputOutputAndBoundaryPorts(int p)
    {
        var graph = new PortGraph(p);
        int q = 5 - p;
        var first = from i in Enumerable.Range(0, p) from k in Enumerable.Range(0, 4)
            select Link($"root/P{i}", k, $"root/H{k}", i);
        var last = from k in Enumerable.Range(0, 4) from j in Enumerable.Range(0, q)
            select Link($"root/H{k}", j, $"root/P{p + j}", k);
        var inputs = Enumerable.Range(0, p).Select(i => Link($"S{i}", 0, $"root/P{i}", 0, null));
        var outputs = Enumerable.Range(0, q).Select(j => Link($"root/P{p + j}", 0, $"T{j}", 0, null));

        CollectionAssert.AreEqual(first.Concat(last).Concat(inputs).Concat(outputs).ToArray(), graph.Edges.ToArray());
        Assert.AreEqual(5, graph.Vertices.Values.Count(vertex => vertex.IsExternal));
        CheckIncidence(graph, 9);
    }

    [DataTestMethod]
    [DataRow("root/P0", 1, 4)]
    [DataRow("root/H0", 3, 2)]
    [DataRow("root/P4", 4, 1)]
    public void ExpandingEachRoleReplacesOnlyThatLeafAndCanNest(string path, int p, int q)
    {
        var graph = new PortGraph();
        var original = graph.Vertices;
        var originalEdges = graph.Edges;
        var originalIncident = originalEdges.Where(edge => edge.Source.Vertex == path || edge.Target.Vertex == path).ToArray();
        var unaffected = originalEdges.Except(originalIncident).ToArray();

        Assert.IsTrue(graph.TryExpand(path));
        var module = graph.Modules[path];
        Assert.AreEqual(new Degree(p, q), module.Signature);
        CollectionAssert.AreEqual(new[] { p, 4, q }, module.Layers.Select(layer => layer.Count).ToArray());
        Assert.IsFalse(graph.Vertices.ContainsKey(path));
        CollectionAssert.AreEqual(originalIncident.Select(edge => edge.Source.Vertex == path
            ? edge with { Source = new($"{path}/P{p + edge.Source.Index}", 0) }
            : edge with { Target = new($"{path}/P{edge.Target.Index}", 0) }).ToArray(),
            graph.Edges.Where(edge => edge.Owner != path && (Inside(edge.Source.Vertex, path) || Inside(edge.Target.Vertex, path))).ToArray());
        CollectionAssert.AreEqual(unaffected, graph.Edges.Where(edge => !Inside(edge.Source.Vertex, path) && !Inside(edge.Target.Vertex, path)).ToArray());
        CollectionAssert.AreEquivalent(original.Values.Where(vertex => vertex.Path != path).ToArray(),
            graph.Vertices.Values.Where(vertex => original.ContainsKey(vertex.Path)).ToArray());
        CheckIncidence(graph, 17);

        Assert.IsTrue(graph.TryExpand(path + "/P0"));
        Assert.IsFalse(graph.Vertices.ContainsKey(path + "/P0"));
        CheckIncidence(graph, 25);
        Assert.AreEqual(new Port(path + "/P0/P0", 0), graph.Modules[path].Inputs[0]);
    }

    [DataTestMethod]
    [DataRow("root/P1", "root/H2", "root/P1/P3", "root/H2/P1")]
    [DataRow("root/H2", "root/P4", "root/H2/P4", "root/P4/P2")]
    public void AdjacentExpandedSlotsResolveEachEndAndDoNotConnectNonadjacentLayers(string source, string target,
        string realSource, string realTarget)
    {
        var graph = new PortGraph();
        var original = graph.Edges.Single(edge => edge.Source.Vertex == source && edge.Target.Vertex == target);

        Assert.IsTrue(graph.TryExpand(source));
        Assert.IsTrue(graph.TryExpand(target));
        var expected = Link(realSource, 0, realTarget, 0);
        Assert.AreEqual(expected, graph.Edges.Single(edge => Inside(edge.Source.Vertex, source) && Inside(edge.Target.Vertex, target)));
        Assert.AreEqual(original.Owner, expected.Owner);
        foreach (var edge in graph.Edges.Where(edge => edge.Owner is not null))
        {
            var layers = graph.Modules[edge.Owner!].Layers;
            int InLayer(string vertex) => Enumerable.Range(0, 3).Single(i => layers[i].Any(slot => vertex == slot || Inside(vertex, slot)));
            Assert.AreEqual(InLayer(edge.Source.Vertex) + 1, InLayer(edge.Target.Vertex));
        }
        CheckIncidence(graph, 25);
        graph.Collapse(source);
        Assert.IsTrue(graph.Edges.Contains(expected with { Source = original.Source }));
        Assert.IsTrue(graph.Modules.ContainsKey(target));
        graph.Collapse(target);
        Assert.IsTrue(graph.Edges.Contains(original));
    }

    [TestMethod]
    public void ReplacingBothResolvedBoundaryLeavesContinuesTheSameParentEdge()
    {
        var graph = new PortGraph();
        Assert.IsTrue(graph.TryExpand("root/P1"));
        Assert.IsTrue(graph.TryExpand("root/H2"));
        var before = graph.Edges.ToArray();
        var original = Link("root/P1/P3", 0, "root/H2/P1", 0);

        Assert.IsTrue(graph.TryExpand(original.Source.Vertex));
        Assert.IsTrue(graph.TryExpand(original.Target.Vertex));

        var expected = Link("root/P1/P3/P4", 0, "root/H2/P1/P0", 0);
        Assert.AreEqual(expected, graph.Edges.Single(edge => Inside(edge.Source.Vertex, "root/P1")
            && Inside(edge.Target.Vertex, "root/H2")));
        CheckIncidence(graph, 41);
        graph.Collapse(original.Target.Vertex);
        graph.Collapse(original.Source.Vertex);
        CollectionAssert.AreEqual(before, graph.Edges.ToArray());
    }

    [TestMethod]
    public void CollapseRestoresOrderedEdgesAndReopeningRestoresAddresses()
    {
        var graph = new PortGraph();
        Assert.IsTrue(graph.TryExpand("root/H1"));
        var original = graph.Edges.ToArray();
        Assert.IsTrue(graph.TryExpand("root/P0"));
        var expanded = graph.Edges.ToArray();
        Assert.IsTrue(graph.TryExpand("root/P0/P2"));

        graph.Collapse("root/P0");
        CollectionAssert.AreEqual(original, graph.Edges.ToArray());
        Assert.IsTrue(graph.TryExpand("root/P0"));
        CollectionAssert.AreEqual(expanded, graph.Edges.ToArray());
    }

    [TestMethod]
    public void IndependentReplacementOrderDoesNotChangeTheGraph()
    {
        var graph = new PortGraph();
        var reversed = new PortGraph();
        Assert.IsTrue(graph.TryExpand("root/P1"));
        Assert.IsTrue(graph.TryExpand("root/H2"));
        Assert.IsTrue(reversed.TryExpand("root/H2"));
        Assert.IsTrue(reversed.TryExpand("root/P1"));

        CollectionAssert.AreEqual(graph.Edges.ToArray(), reversed.Edges.ToArray());
    }

    [DataTestMethod]
    [DataRow("S0")]
    [DataRow("T0")]
    public void ExternalBoundaryCannotBeExpanded(string path)
    {
        var graph = new PortGraph();

        Assert.ThrowsException<ArgumentException>(() => graph.TryExpand(path));
    }

    [TestMethod]
    public void BudgetRejectionLeavesTheCurrentSnapshotUnchanged()
    {
        var graph = new PortGraph();
        string path = "root/P0";
        for (int i = 0; i < PortGraph.MaxReplacements; i++)
        {
            Assert.IsTrue(graph.TryExpand(path));
            path += "/P0";
        }
        var edges = graph.Edges;

        Assert.IsFalse(graph.TryExpand(path));
        Assert.AreSame(edges, graph.Edges);
    }

    private static void CheckIncidence(PortGraph graph, int leafCount)
    {
        Assert.AreEqual(leafCount, graph.Vertices.Values.Count(vertex => !vertex.IsExternal));
        Assert.AreEqual(25 + 20 * (graph.Modules.Count - 1), graph.Edges.Count);
        Assert.AreEqual(graph.Edges.Count, graph.Edges.Select(edge => (edge.Source.Vertex, edge.Target.Vertex)).Distinct().Count());
        Assert.IsTrue(graph.Edges.All(edge => graph.Vertices.ContainsKey(edge.Source.Vertex) && graph.Vertices.ContainsKey(edge.Target.Vertex)));
        foreach (var vertex in graph.Vertices.Values)
        {
            int[] inputs = graph.Edges.Where(edge => edge.Target.Vertex == vertex.Path).Select(edge => edge.Target.Index).Order().ToArray();
            int[] outputs = graph.Edges.Where(edge => edge.Source.Vertex == vertex.Path).Select(edge => edge.Source.Index).Order().ToArray();
            var expected = vertex.Role switch
            {
                VertexRole.First => new Degree(1, 4),
                VertexRole.Last => new Degree(4, 1),
                VertexRole.Source => new Degree(0, 1),
                VertexRole.Terminal => new Degree(1, 0),
                _ => graph.Modules[vertex.Path[..vertex.Path.LastIndexOf('/')]].Signature
            };
            Assert.AreEqual(expected, vertex.Degree, vertex.Path);
            CollectionAssert.AreEqual(Enumerable.Range(0, expected.Incoming).ToArray(), inputs, vertex.Path);
            CollectionAssert.AreEqual(Enumerable.Range(0, expected.Outgoing).ToArray(), outputs, vertex.Path);
        }
    }

    private static bool Inside(string vertex, string slot) => vertex.StartsWith(slot + "/", StringComparison.Ordinal);

    private static Edge Link(string source, int output, string target, int input, string? owner = PortGraph.Root) =>
        new(new(source, output), new(target, input), owner);
}
