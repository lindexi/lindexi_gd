using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MathGraph.LayerPlanner.Tests;

[TestClass]
public sealed class LayerPlannerRangeTests
{
    [TestMethod]
    [DataRow(1)]
    [DataRow(2)]
    [DataRow(4)]
    public void DefaultTenToSixEndsWithSixRealNodes(int layerCount)
    {
        var plan = LayerPlanner.TryCreatePlan(new(10, 6, layerCount));

        Assert.IsNotNull(plan);
        Assert.AreEqual((10, layerCount, 6, 6),
            (plan.InputBoundary.Count, plan.Layers.Count, plan.Layers[^1].Count, plan.OutputBoundary.Count));
    }

    [TestMethod]
    [DataRow(null, null, 1, 6, 10)]
    [DataRow(8, null, 2, 6, 6)]
    [DataRow(5, null, 1, 6, 10)]
    [DataRow(8, 7, 2, 6, 6)]
    public void WidthQueryIgnoresOnlyTheEditedLayer(int? first, int? second, int layerIndex, int min, int max)
    {
        var options = new LayerPlannerOptions(10, 6, 2, FixedWidths: [first, second]);

        CollectionAssert.AreEqual(new[] { new LayerRange(min, max) }, LayerPlanner.GetFeasibleWidths(options, layerIndex).ToArray());
    }

    [TestMethod]
    public void FixedNonFirstWidthRestrictsEarlierLayerRange()
    {
        var options = new LayerPlannerOptions(10, 6, 3, FixedWidths: [null, 7]);

        CollectionAssert.AreEqual(new[] { new LayerRange(7, 10) }, LayerPlanner.GetFeasibleWidths(options, 1).ToArray());
    }

    [TestMethod]
    public void IndividuallyFeasibleWidthsCanConflictWhenCombined()
    {
        var options = new LayerPlannerOptions(10, 6, 3);
        var conflict = options with { FixedWidths = [7, 8] };

        CollectionAssert.AreEqual(new[] { new LayerRange(6, 10) }, LayerPlanner.GetFeasibleWidths(options, 1).ToArray());
        CollectionAssert.AreEqual(new[] { new LayerRange(6, 10) }, LayerPlanner.GetFeasibleWidths(options, 2).ToArray());
        Assert.AreEqual(0, LayerPlanner.GetFeasibleWidths(conflict, 3).Count);
        Assert.IsNull(LayerPlanner.TryCreatePlan(conflict));
    }

    [TestMethod]
    public void ImpossibleFirstWidthLeavesNoOptionsForTheSecondLayer()
    {
        var options = new LayerPlannerOptions(10, 6, 2, FixedWidths: [5]);

        Assert.AreEqual(0, LayerPlanner.GetFeasibleWidths(options, 2).Count);
    }

    [TestMethod]
    public void CustomWidthsPreserveGapsEvenWhenEditingANonFirstLayer()
    {
        var options = new LayerPlannerOptions(6, 6, 2, [new(1, 1), new(3, 3)], [6, 3]);

        CollectionAssert.AreEqual(new[] { new LayerRange(2, 2), new LayerRange(4, 4), new LayerRange(6, 6) },
            LayerPlanner.GetFeasibleWidths(options, 2).ToArray());
    }

    [TestMethod]
    public void CustomWidthQueryAccountsForSimpleGraphCompatibilityWithFixedSuffix()
    {
        var options = new LayerPlannerOptions(6, 6, 2, [new(1, 1), new(3, 3)], [null, 2]);

        CollectionAssert.AreEqual(new[] { new LayerRange(6, 6) }, LayerPlanner.GetFeasibleWidths(options, 1).ToArray());
    }

    [TestMethod]
    public void SessionSnapshotsFixedWidthsAndKeepsThemAfterReset()
    {
        int?[] widths = [null, 7, null];
        var session = new LayerPlannerSession(new(10, 6, 3, FixedWidths: widths));
        widths[1] = 8;
        session.SelectWidth(9);
        session.SelectWidth(7);
        session.ResetToLayer(1);

        Assert.AreEqual(7, session.GetChoices().Single().Width);
    }

    [TestMethod]
    [DataRow(100, 1, 7, 128)]
    [DataRow(6, 6, 0, 128)]
    public void DefaultLayerCountRangeIsInclusive(int p, int q, int min, int max)
    {
        CollectionAssert.AreEqual(new[] { new LayerRange(min, max) }, LayerPlanner.GetFeasibleLayerCounts(new(p, q, 3)).ToArray());
    }

    [TestMethod]
    [DataRow(6, false)]
    [DataRow(7, true)]
    public void GenerationAgreesWithDefaultLayerCountLowerBound(int layerCount, bool feasible)
    {
        Assert.AreEqual(feasible, LayerPlanner.TryCreatePlan(new(100, 1, layerCount)) is not null);
    }

    [TestMethod]
    public void LayerCountQueryKeepsFixedWidthsBeyondCurrentLayerCount()
    {
        var options = new LayerPlannerOptions(10, 6, 0, FixedWidths: [null, 8]);

        CollectionAssert.AreEqual(new[] { new LayerRange(3, 128) }, LayerPlanner.GetFeasibleLayerCounts(options).ToArray());
    }

    [TestMethod]
    public void LayerCountQueryReturnsEmptyWhenDefaultDegreesCannotGrow()
    {
        Assert.AreEqual(0, LayerPlanner.GetFeasibleLayerCounts(new(1, 2, 0)).Count);
    }

    [TestMethod]
    [DataRow(false, 0)]
    [DataRow(true, 1)]
    public void CustomLayerCountRangeDoesNotAppendIncompatibleRealLayers(bool allowSingleton, int max)
    {
        LayerDegree[] degrees = allowSingleton ? [new(2, 2)] : [];

        CollectionAssert.AreEqual(new[] { new LayerRange(0, max) }, LayerPlanner.GetFeasibleLayerCounts(new(2, 2, 0, degrees)).ToArray());
    }

    [TestMethod]
    public void AWidthInACustomGapCannotBeGenerated()
    {
        var options = new LayerPlannerOptions(6, 6, 2, [new(1, 1), new(3, 3)], [6, 3]);

        Assert.IsNull(LayerPlanner.TryCreatePlan(options));
    }

    [TestMethod]
    [DataRow(false)]
    [DataRow(true)]
    public void OneShotGenerationHonorsQueriedLayerCountAndFixedWidths(bool custom)
    {
        var draft = custom
            ? new LayerPlannerOptions(6, 6, 0, [new(1, 1), new(3, 3)], [6])
            : new LayerPlannerOptions(10, 6, 0, FixedWidths: [8]);
        const int layerCount = 2;
        Assert.IsTrue(LayerPlanner.GetFeasibleLayerCounts(draft).Any(range => range.Min <= layerCount && layerCount <= range.Max));
        var options = draft with { LayerCount = layerCount };
        int firstWidth = draft.FixedWidths![0].GetValueOrDefault();
        int secondWidth = LayerPlanner.GetFeasibleWidths(options, 2).First().Min;
        options = options with { FixedWidths = [firstWidth, secondWidth] };

        var plan = LayerPlanner.TryCreatePlan(options);

        Assert.IsNotNull(plan);
        CollectionAssert.AreEqual(new[] { firstWidth, secondWidth }, plan.Layers.Select(layer => layer.Count).ToArray());
        Assert.AreEqual((options.P, options.Q), (plan.InputBoundary.Count, plan.OutputBoundary.Count));
        var repeated = LayerPlanner.TryCreatePlan(options);
        Assert.IsNotNull(repeated);
        CollectionAssert.AreEqual(plan.Layers.SelectMany(layer => layer).ToArray(), repeated.Layers.SelectMany(layer => layer).ToArray());
        CollectionAssert.AreEqual(plan.Connections.ToArray(), repeated.Connections.ToArray());
    }

    [TestMethod]
    public void WidthRangeReportsExhaustedSearchBudgetInsteadOfAPartialRange()
    {
        var options = new LayerPlannerOptions(6, 6, 2, [new(1, 1), new(3, 3)]);

        var error = Assert.ThrowsException<LayerPlannerBudgetExceededException>(() =>
            LayerPlanner.GetFeasibleWidths(options, 2, new(MaxStates: 1)));

        Assert.AreEqual((LayerPlannerBudget.States, 1), (error.Budget, error.Limit));
    }
}
