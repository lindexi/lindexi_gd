using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MathGraph.WidthDrivenLayers.Tests;

[TestClass]
public class WidthDrivenGraphTests
{
    [TestMethod]
    [DataRow(10, 6, 8, 6)]
    [DataRow(6, 10, 6, 8)]
    [DataRow(6, 6, 6, 6)]
    public void WhenWidthsAreAutomaticThenTheySmoothTowardTheSmallerPort(int inputs, int outputs, int first, int last)
    {
        var graph = WidthDrivenGraph.Build(inputs, outputs, 2);

        CollectionAssert.AreEqual(new[] { first, last }, graph.LayerWidths.ToArray());
    }

    [TestMethod]
    public void WhenAnInternalLayerExpandsThenEdgesFollowTheDeterministicCycle()
    {
        var graph = WidthDrivenGraph.Build(2, 3, [2, 5, 3]);
        LayerEdge[] expected =
        [
            new(0, 0, 0), new(0, 1, 1),
            new(1, 0, 0), new(1, 1, 1), new(1, 0, 2), new(1, 1, 3), new(1, 0, 4),
            new(2, 0, 0), new(2, 1, 1), new(2, 2, 2), new(2, 3, 0), new(2, 4, 1),
            new(3, 0, 0), new(3, 1, 1), new(3, 2, 2)
        ];

        CollectionAssert.AreEqual(expected, graph.Edges.ToArray());
    }

    [TestMethod]
    [DataRow(0, 0, 0, 1)]
    [DataRow(1, 0, 1, 3)]
    [DataRow(1, 1, 1, 2)]
    [DataRow(2, 4, 1, 1)]
    [DataRow(3, 0, 2, 1)]
    [DataRow(3, 2, 1, 1)]
    [DataRow(4, 0, 1, 0)]
    public void WhenGraphIsBuiltThenDegreeReflectsGeneratedEdges(int column, int index, int incoming, int outgoing)
    {
        var graph = WidthDrivenGraph.Build(2, 3, [2, 5, 3]);

        Assert.AreEqual(new VertexDegree(incoming, outgoing), graph.GetDegree(column, index));
    }

    [TestMethod]
    public void WhenThereAreNoRealLayersThenEqualPortsArePairedInOrder()
    {
        var graph = WidthDrivenGraph.Build(2, 2, 0);

        CollectionAssert.AreEqual(new LayerEdge[] { new(0, 0, 0), new(0, 1, 1) }, graph.Edges.ToArray());
    }

    [TestMethod]
    public void WhenThereAreNoPortsThenTheZeroLayerGraphHasNoEdges()
    {
        var graph = WidthDrivenGraph.Build(0, 0, 0);

        Assert.AreEqual(0, graph.Edges.Count);
    }

    [TestMethod]
    public void WhenPortsDifferThenZeroLayersAreRejected() =>
        Assert.ThrowsException<ArgumentException>(() => WidthDrivenGraph.Build(2, 3, 0));

    [TestMethod]
    public void WhenThereIsOneLayerThenItMustFitBothPorts() =>
        Assert.ThrowsException<ArgumentException>(() => WidthDrivenGraph.Build(10, 6, [7]));

    [TestMethod]
    public void WhenTheSmallestWidthFitsThenLayerRangeSeparatesMathAndBudget()
    {
        var range = WidthDrivenGraph.GetLayerCountRange(2, 3, new GraphBudget(MaxVertices: 9, MaxEdges: 7));

        Assert.AreEqual(new FeasibleRange(new(1, null), new(1, 3)), range);
    }

    [TestMethod]
    public void WhenOnlyDirectPairingFitsThenBudgetRangeOnlyContainsZero()
    {
        var range = WidthDrivenGraph.GetLayerCountRange(2, 2, new GraphBudget(MaxEdges: 3));

        Assert.AreEqual(new FeasibleRange(new(0, null), new(0, 0)), range);
    }

    [TestMethod]
    public void WhenExactlyOnePortSideIsEmptyThenThereIsNoFeasibleLayerCount()
    {
        var range = WidthDrivenGraph.GetLayerCountRange(0, 2);

        Assert.AreEqual(default(FeasibleRange), range);
    }

    [TestMethod]
    public void WhenAnInternalLayerIsQueriedThenBothAdjacentEdgesCountAgainstBudget()
    {
        var range = WidthDrivenGraph.GetLayerWidthRange(2, 3, 3, 1, new GraphBudget(MaxEdges: 15));

        Assert.AreEqual(new FeasibleRange(new(1, null), new(1, 5)), range);
    }

    [TestMethod]
    public void WhenUniformWidthIsQueriedThenEveryInternalConnectionCountsAgainstBudget()
    {
        var range = WidthDrivenGraph.GetFixedWidthRange(10, 6, 3, new GraphBudget(MaxEdges: 23));

        Assert.AreEqual(new FeasibleRange(new(1, 6), new(1, 3)), range);
    }

    [TestMethod]
    public void WhenIdealWidthsExceedBudgetThenAutoUsesTheLargestFittingCap()
    {
        var graph = WidthDrivenGraph.Build(10, 6, 2, budget: new GraphBudget(MaxEdges: 23));

        CollectionAssert.AreEqual(new[] { 7, 6 }, graph.LayerWidths.ToArray());
    }

    [TestMethod]
    public void WhenFixedWidthFitsThenEveryLayerUsesIt()
    {
        var graph = WidthDrivenGraph.Build(10, 6, 3, fixedWidth: 3, budget: new GraphBudget(MaxEdges: 22));

        CollectionAssert.AreEqual(new[] { 3, 3, 3 }, graph.LayerWidths.ToArray());
    }

    [TestMethod]
    public void WhenFixedWidthExceedsBudgetThenItIsNotSilentlyReduced() =>
        Assert.ThrowsException<InvalidOperationException>(() =>
            WidthDrivenGraph.Build(10, 6, 3, fixedWidth: 4, budget: new GraphBudget(MaxEdges: 23)));

    [TestMethod]
    public void WhenPortSumExceedsIntCapacityThenBuildRejectsBeforeAllocation() =>
        Assert.ThrowsException<InvalidOperationException>(() =>
            WidthDrivenGraph.Build(int.MaxValue, int.MaxValue, 0, budget: new GraphBudget(int.MaxValue, long.MaxValue, long.MaxValue)));

    [TestMethod]
    public void WhenInternalWidthExceedsCapacityThenBuildRejectsBeforeAllocation() =>
        Assert.ThrowsException<InvalidOperationException>(() =>
            WidthDrivenGraph.Build(1, 1, [1, int.MaxValue, 1], new GraphBudget(int.MaxValue, long.MaxValue, long.MaxValue)));
}
