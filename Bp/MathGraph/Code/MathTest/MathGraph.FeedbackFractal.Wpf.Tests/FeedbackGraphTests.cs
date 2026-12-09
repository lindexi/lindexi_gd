using MathGraph.FeedbackFractal.Wpf.Model;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MathGraph.FeedbackFractal.Wpf.Tests;

[TestClass]
public class FeedbackGraphTests
{
    [TestMethod]
    public void RootHasExactlyTheDocumentedOrderedEdges()
    {
        string[] expected =
        [
            "I1:0>root/A:0", "I2:0>root/B:0", "I3:0>root/C:0", "root/D:0>O1:0", "root/E:0>O2:0",
            "root/A:0>root/F1:0", "root/A:1>root/F2:0", "root/B:0>root/F1:1", "root/B:1>root/F2:1", "root/C:0>root/F1:2", "root/C:1>root/F2:2",
            "root/F1:0>root/D:0", "root/F1:1>root/E:0", "root/F2:0>root/D:1", "root/F2:1>root/E:1",
            "root/D:1>root/R1:0*", "root/D:2>root/R2:0*", "root/E:1>root/R1:1*", "root/E:2>root/R2:1*",
            "root/R1:0>root/A:1*", "root/R1:1>root/B:1*", "root/R1:2>root/C:1*", "root/R2:0>root/A:2*", "root/R2:1>root/B:2*", "root/R2:2>root/C:2*"
        ];
        CollectionAssert.AreEquivalent(expected, new FeedbackGraph().Edges.Select(Describe).ToArray());
    }

    [TestMethod]
    public void RootHasOrderedExternalInterface()
    {
        var root = new FeedbackGraph().GetBoundary("root");
        CollectionAssert.AreEqual(new[] { new Port("root/A", 0), new Port("root/B", 0), new Port("root/C", 0) }, root.Inputs.ToArray());
        CollectionAssert.AreEqual(new[] { new Port("root/D", 0), new Port("root/E", 0) }, root.Outputs.ToArray());
    }

    [TestMethod]
    public void RootHasTheNineRealSignatures()
    {
        var graph = new FeedbackGraph();
        string[] expected = ["A:32", "B:32", "C:32", "F1:32", "F2:32", "D:23", "E:23", "R1:23", "R2:23"];
        CollectionAssert.AreEquivalent(expected, graph.Leaves.Select(path =>
        {
            var degree = graph.GetDegree(path);
            return $"{path[5..]}:{degree.Incoming}{degree.Outgoing}";
        }).ToArray());
    }

    [TestMethod]
    public void ActualAdjacencyContainsAClosedDirectedWalk()
    {
        string[] walk = ["root/A", "root/F1", "root/D", "root/R1", "root/A"];
        var pairs = new FeedbackGraph().Edges.Select(e => (e.Source.Id, e.Target.Id)).ToHashSet();
        Assert.IsTrue(walk.Zip(walk.Skip(1)).All(pairs.Contains));
    }

    [DataTestMethod]
    [DataRow("root/A", false)]
    [DataRow("root/D", true)]
    [DataRow("root/A/D", true)]
    [DataRow("root/D/D", false)]
    public void ReplacementKeepsAllOldEdgesAndInsertsExactOrientedCopy(string path, bool reverse)
    {
        var graph = new FeedbackGraph();
        var parent = path[..path.LastIndexOf('/')];
        if (parent != "root") graph.Expand(parent);
        var oldEdges = graph.Edges.ToArray();
        int oldLeaves = graph.Leaves.Count;
        var root = new FeedbackGraph();
        var rootBoundary = root.GetBoundary("root");
        var inputs = (reverse ? rootBoundary.Outputs : rootBoundary.Inputs).Select(Nested).ToArray();
        var outputs = (reverse ? rootBoundary.Inputs : rootBoundary.Outputs).Select(Nested).ToArray();
        var expected = oldEdges.Select(e => e with
        {
            Source = e.Source.Id == path ? outputs[e.Source.Index] : e.Source,
            Target = e.Target.Id == path ? inputs[e.Target.Index] : e.Target
        }).Concat(root.Edges.Where(e => e.Source.Id.StartsWith("root/") && e.Target.Id.StartsWith("root/")).Select(e =>
            reverse ? new Edge(Nested(e.Target), Nested(e.Source), e.IsFeedback) : new Edge(Nested(e.Source), Nested(e.Target), e.IsFeedback))).ToArray();

        graph.Expand(path);

        CollectionAssert.AreEquivalent(expected, graph.Edges.ToArray());
        CollectionAssert.AreEqual(inputs, graph.GetBoundary(path).Inputs.ToArray());
        CollectionAssert.AreEqual(outputs, graph.GetBoundary(path).Outputs.ToArray());
        Assert.AreEqual((oldLeaves + 8, oldEdges.Length + 20, false), (graph.Leaves.Count, graph.Edges.Count, graph.Leaves.Contains(path)));

        Port Nested(Port p) => new(path + p.Id[4..], p.Index);
    }

    [DataTestMethod]
    [DataRow("root/D", "root/R1")]
    [DataRow("root/R1", "root/D")]
    public void AdjacentReversedModulesConnectThroughNestedExposedLeaves(string first, string second)
    {
        var graph = Expanded(first, second, "root/D/B", "root/R1/D");
        var crossing = graph.Edges.Where(e => e.Source.Id.StartsWith("root/D/") && e.Target.Id.StartsWith("root/R1/")).ToArray();
        CollectionAssert.AreEqual(new[] { new Edge(new("root/D/B/A", 0), new("root/R1/D/A", 0), true) }, crossing);
    }

    [TestMethod]
    public void MixedNestedLeavesKeepTheirDegreeAndAllPortsAreUniqueAndContinuous()
    {
        var graph = Expanded("root/A", "root/D", "root/R2", "root/A/R1", "root/D/D", "root/R2/A", "root/D/D/E");
        var degrees = graph.Leaves.Select(path => graph.GetDegree(path)).ToArray();
        var incoming = graph.Edges.ToLookup(e => e.Target.Id, e => e.Target.Index);
        var outgoing = graph.Edges.ToLookup(e => e.Source.Id, e => e.Source.Index);

        Assert.AreEqual(65, graph.Leaves.Count);
        Assert.AreEqual(165, graph.Edges.Count);
        Assert.IsTrue(degrees.All(d => d == new Degree(3, 2) || d == new Degree(2, 3)));
        Assert.IsTrue(graph.Leaves.All(path =>
            incoming[path].Order().SequenceEqual(Enumerable.Range(0, graph.GetDegree(path).Incoming)) &&
            outgoing[path].Order().SequenceEqual(Enumerable.Range(0, graph.GetDegree(path).Outgoing))));
    }

    [TestMethod]
    public void MixedNestedGraphContainsOnlyRealEndpointsAndNoRepeatedPairs()
    {
        var graph = Expanded("root/A", "root/D", "root/R2", "root/A/R1", "root/D/D", "root/R2/A");
        var actualIds = graph.Leaves.Concat(new[] { "I1", "I2", "I3", "O1", "O2" }).ToHashSet();
        var pairs = graph.Edges.Select(e => (e.Source.Id, e.Target.Id)).ToHashSet();

        Assert.AreEqual(graph.Edges.Count, pairs.Count);
        Assert.IsTrue(pairs.All(p => actualIds.Contains(p.Item1) && actualIds.Contains(p.Item2) && !pairs.Contains((p.Item2, p.Item1))));
    }

    [TestMethod]
    public void CollapseRestoresOriginalLeafButKeepsTheAdjacentBranch()
    {
        var graph = Expanded("root/D", "root/R1", "root/R1/D", "root/D/B");
        var expected = Expanded("root/R1", "root/R1/D");

        graph.Collapse("root/D");

        CollectionAssert.AreEquivalent(Snapshot(expected), Snapshot(graph));
    }

    [TestMethod]
    public void ResetRestoresCompleteInitialTemplate()
    {
        var graph = Expanded("root/D", "root/R1", "root/R1/D", "root/D/B");
        graph.Reset();
        CollectionAssert.AreEquivalent(Snapshot(new FeedbackGraph()), Snapshot(graph));
    }

    [TestMethod]
    public void ManualExpansionCanFollowADeepBranch()
    {
        var graph = new FeedbackGraph();
        string path = "root/A";
        for (int i = 0; i < 32; i++)
        {
            graph.Expand(path);
            path += "/A";
        }
        Assert.AreEqual(32, graph.ExpandedPaths.Count);
    }

    private static FeedbackGraph Expanded(params string[] paths)
    {
        var graph = new FeedbackGraph();
        foreach (string path in paths) graph.Expand(path);
        return graph;
    }

    private static string Describe(Edge edge) => $"{edge.Source.Id}:{edge.Source.Index}>{edge.Target.Id}:{edge.Target.Index}{(edge.IsFeedback ? "*" : "")}";
    private static string[] Snapshot(FeedbackGraph graph) => graph.Leaves.Concat(graph.ExpandedPaths.Select(p => "module:" + p))
        .Concat(graph.Edges.Select(Describe)).ToArray();
}
