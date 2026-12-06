using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MathGraph.LayerPlanner.Tests;

[TestClass]
public sealed class LayerPlannerTests
{
    [TestMethod]
    public void DefaultOneLayerTenToSixUsesTwoStraightNodesAndFourMerges()
    {
        var choice = LayerPlanner.GetChoices(new(10, 6, 1)).Single(x => x.IsGloballyFeasible);

        CollectionAssert.AreEquivalent(new[] { new LayerDegreeCount(new(1, 1), 2), new LayerDegreeCount(new(2, 1), 4) },
            choice.DegreeCounts.ToArray());
    }

    [TestMethod]
    public void DuplicateDegreePairsProduceOneCanonicalType()
    {
        var choice = LayerPlanner.GetChoices(new(4, 4, 1, [new(1, 1), new(1, 1)])).Single();

        Assert.AreEqual(new LayerDegreeCount(new(1, 1), 4), choice.DegreeCounts.Single());
    }

    [TestMethod]
    public void ConsecutiveSingletonLayersCannotBeJoinedByTwoEdges()
    {
        Assert.IsNull(LayerPlanner.TryCreatePlan(new(2, 2, 2, [new(2, 2)])));
    }

    [TestMethod]
    public void ExactChoiceDistinguishesEqualWidthAndOutgoingEdgeCount()
    {
        var session = new LayerPlannerSession(new(2, 2, 2, [new(1, 1), new(1, 2), new(1, 3), new(2, 1)]));
        var choices = session.GetChoices().Where(x => x.Width == 2 && x.OutgoingEdges == 4).ToArray();
        var impossible = choices.Single(x => x.DegreeCounts.Any(term => term.Degree == new LayerDegree(1, 3)));
        var possible = choices.Single(x => x.DegreeCounts.SequenceEqual([new(new(1, 2), 2)]));

        _ = Assert.ThrowsException<ArgumentException>(() => session.SelectChoice(impossible));
        Assert.AreEqual(0, session.SelectedLayerCount);
        CollectionAssert.AreEqual(possible.DegreeCounts.ToArray(), session.SelectChoice(possible).DegreeCounts.ToArray());
    }

    [TestMethod]
    public void SelectWidthChoosesAFeasibleCombinationAmongEqualWidths()
    {
        var session = new LayerPlannerSession(new(2, 3, 1, [new(1, 1), new(1, 2)]));
        _ = session.GetChoices();

        Assert.AreEqual(3L, session.SelectWidth(2).OutgoingEdges);
    }

    [TestMethod]
    public void CompletingASelectedPrefixDoesNotAdvanceTheSession()
    {
        var session = new LayerPlannerSession(new(10, 6, 2));
        session.SelectWidth(8);

        _ = session.TryComplete();

        Assert.AreEqual(1, session.SelectedLayerCount);
    }

    [TestMethod]
    public void CompletingASelectedPrefixKeepsItsWidth()
    {
        var session = new LayerPlannerSession(new(10, 6, 2));
        session.SelectWidth(8);

        var plan = session.TryComplete();

        Assert.IsNotNull(plan);
        Assert.AreEqual(8, plan.Layers[0].Count);
    }

    [TestMethod]
    public void RejectedWidthDoesNotAdvanceTheSession()
    {
        var session = new LayerPlannerSession(new(3, 2, 1));
        _ = Assert.ThrowsException<ArgumentOutOfRangeException>(() => session.SelectWidth(3));

        Assert.AreEqual(0, session.SelectedLayerCount);
    }

    [TestMethod]
    public void DenseInteriorCutContainsEachNodePairExactlyOnce()
    {
        var plan = CreateDensePlan();
        var expected = Enumerable.Range(0, 2).SelectMany(source => Enumerable.Range(0, 2).Select(target => (source, target)));
        var actual = plan.Connections.Where(c => c.Source.Node.LayerIndex == 1)
            .Select(c => (c.Source.Node.NodeIndex, c.Target.Node.NodeIndex));

        CollectionAssert.AreEquivalent(expected.ToArray(), actual.ToArray());
    }

    [TestMethod]
    [DataRow(1, 1, 2)]
    [DataRow(3, 2, 1)]
    [DataRow(10, 6, 2)]
    [DataRow(2, 2, 0)]
    public void GeneratedGraphUsesEveryPortOnceInSourceOrder(int p, int q, int layers)
    {
        var plan = LayerPlanner.TryCreatePlan(new(p, q, layers));

        Assert.IsNotNull(plan);
        AssertCompleteSimpleWiring(plan);
    }

    [TestMethod]
    public void DenseCustomGraphUsesEveryPortOnceInSourceOrder()
    {
        AssertCompleteSimpleWiring(CreateDensePlan());
    }

    [TestMethod]
    public void ZeroLayersWireEqualBoundariesDirectlyEvenWithNoAllowedDegrees()
    {
        var options = new LayerPlannerOptions(2, 2, 0, []);
        var plan = LayerPlanner.TryCreatePlan(options);

        Assert.IsNotNull(plan);
        Assert.AreEqual(0, plan.Layers.Count);
        CollectionAssert.AreEqual(new[] { new LayerNode(new(0, 0), 0, 1), new LayerNode(new(0, 1), 0, 1) }, plan.InputBoundary.ToArray());
        CollectionAssert.AreEqual(new[] { new LayerNode(new(1, 0), 1, 0), new LayerNode(new(1, 1), 1, 0) }, plan.OutputBoundary.ToArray());
        Assert.AreEqual(0, LayerPlanner.GetChoices(options).Count);
    }

    [TestMethod]
    public void ZeroLayersWithUnequalBoundariesAreImpossible()
    {
        Assert.IsNull(LayerPlanner.TryCreatePlan(new(1, 2, 0)));
    }

    [TestMethod]
    [DataRow(1, 100, 100, 100, LayerPlannerBudget.States, 1)]
    [DataRow(100, 1, 100, 100, LayerPlannerBudget.Candidates, 1)]
    [DataRow(100, 100, 3, 100, LayerPlannerBudget.CutEdges, 3)]
    [DataRow(100, 100, 100, 3, LayerPlannerBudget.PlanEdges, 3)]
    public void BudgetExhaustionIsNotReportedAsInfeasibility(int states, int candidates, int cut, int total,
        LayerPlannerBudget budget, int limit)
    {
        var options = new LayerPlannerOptions(2, 2, 2, [new(1, 2), new(2, 1)], [2, 2]);

        var error = Assert.ThrowsException<LayerPlannerBudgetExceededException>(() =>
            LayerPlanner.TryCreatePlan(options, new(states, candidates, cut, total)));

        Assert.AreEqual((budget, limit), (error.Budget, error.Limit));
    }

    private static LayerPlan CreateDensePlan()
    {
        var plan = LayerPlanner.TryCreatePlan(new(2, 2, 2, [new(1, 2), new(2, 1)], [2, 2]));
        Assert.IsNotNull(plan);
        return plan;
    }

    private static void AssertCompleteSimpleWiring(LayerPlan plan)
    {
        var nodes = plan.InputBoundary.Concat(plan.Layers.SelectMany(layer => layer)).Concat(plan.OutputBoundary).ToArray();
        var sourcePorts = nodes.SelectMany(node => Enumerable.Range(0, node.OutputDegree).Select(i => new PortEndpoint(node.Address, i)));
        var targetPorts = nodes.SelectMany(node => Enumerable.Range(0, node.InputDegree).Select(i => new PortEndpoint(node.Address, i)));

        CollectionAssert.AreEqual(sourcePorts.OrderBy(PortKey).ToArray(), plan.Connections.Select(c => c.Source).ToArray());
        CollectionAssert.AreEquivalent(targetPorts.ToArray(), plan.Connections.Select(c => c.Target).ToArray());
        Assert.IsTrue(plan.Connections.All(c => c.Target.Node.LayerIndex == c.Source.Node.LayerIndex + 1));
        Assert.AreEqual(plan.Connections.Count, plan.Connections.Select(c => (c.Source.Node, c.Target.Node)).Distinct().Count());
    }

    private static (int Layer, int Node, int Port) PortKey(PortEndpoint port)
        => (port.Node.LayerIndex, port.Node.NodeIndex, port.PortIndex);
}
