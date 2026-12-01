using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MathGraph.OperatorNovelty.Tests;

[TestClass]
public class NoveltyScoreTests
{
    [TestMethod]
    public void AddedColumnsInExistingSpanScoreZero()
    {
        double[] residual = [3, -2, 5];
        double[,] existing = { { 1, 4 }, { 2, 5 }, { 3, 6 } };
        double[,] added = { { 5 }, { 7 }, { 9 } };

        Assert.AreEqual(0, NoveltyScore.Compute(residual, existing, added));
    }

    [TestMethod]
    public void OrthogonalAddedColumnExplainsOnlyItsResidualComponent()
    {
        double[] residual = [3, 4, 12];
        double[,] existing = { { 1 }, { 0 }, { 0 } };
        double[,] added = { { 0 }, { 2 }, { 0 } };

        Assert.AreEqual(16.0 / 3, NoveltyScore.Compute(residual, existing, added), 1e-12);
    }

    [TestMethod]
    public void NonorthogonalAddedColumnsCombineWithoutDoubleCounting()
    {
        double[] residual = [9, 3, -4, 8];
        double[,] existing = { { 1 }, { 0 }, { 0 }, { 0 } };
        double[,] added = { { 2, 1 }, { 1, 1 }, { 0, 1 }, { 0, 0 } };

        Assert.AreEqual(25.0 / 4, NoveltyScore.Compute(residual, existing, added), 1e-12);
    }

    [TestMethod]
    public void NovelDirectionExcludesTheSpanOfNonorthogonalExistingColumns()
    {
        double[] residual = [13, 7, 4, 0];
        double[,] existing = { { 1, 1 }, { 1, 1 }, { 1, 0 }, { 1, 0 } };
        double[,] added = { { 3 }, { 1 }, { 1 }, { 1 } };

        Assert.AreEqual(4.5, NoveltyScore.Compute(residual, existing, added), 1e-12);
    }

    [TestMethod]
    public void DuplicateAndZeroColumnsDoNotIncreaseRankInEitherJacobian()
    {
        double[] residual = [8, 3, 5];
        double[,] existing = { { 0, 2, -4 }, { 0, 0, 0 }, { 0, 0, 0 } };
        double[,] added = { { 1, 2, 0 }, { 2, -4, 0 }, { 0, 0, 0 } };

        Assert.AreEqual(3, NoveltyScore.Compute(residual, existing, added), 1e-12);
    }

    [TestMethod]
    public void OpposingOutputContributionsCancelAgainstResidual()
    {
        double[] residual = [4, 4];
        double[,] added = { { 1, -2 }, { -1, 2 } };

        Assert.AreEqual(0, NoveltyScore.Compute(residual, new double[2, 0], added));
    }

    [TestMethod]
    public void OpposingOutputColumnsDoNotCancelWhenTheirCoefficientsAreIndependent()
    {
        double[] residual = [4, -4];
        double[,] added = { { 1, -1 }, { -1, 1 } };

        Assert.AreEqual(16, NoveltyScore.Compute(residual, new double[2, 0], added), 1e-12);
    }

    [DataTestMethod]
    [DataRow(1.0, 1.0, 1.0, 1.0)]
    [DataRow(-1.0, -3.0, 2.0, -4.0)]
    [DataRow(-1.0, 1e-300, -1e300, 1e-280)]
    [DataRow(1.0, double.Epsilon, -double.Epsilon, 1e300)]
    [DataRow(2.0, -1e300, 1e-300, -1e290)]
    public void ColumnScalesPreserveScoreAndResidualScaleSquaresIt(
        double residualScale, double existingScale, double firstAddedScale, double secondAddedScale)
    {
        double[] residual = [5 * residualScale, 7 * residualScale, 11 * residualScale];
        double[,] existing = { { existingScale }, { 0 }, { 0 } };
        double[,] added = { { firstAddedScale, 0 }, { firstAddedScale, 0 }, { 0, secondAddedScale } };

        double expected = residualScale * residualScale * (49 + 121) / 3;
        Assert.AreEqual(expected, NoveltyScore.Compute(residual, existing, added), 1e-11);
    }

    [DataTestMethod]
    [DataRow(1e-16, 0.0)]
    [DataRow(1e-9, 4.5)]
    public void NearDependenceUsesTheNormalizedRankTolerance(double smallComponent, double expected)
    {
        double[] residual = [8, 3];
        double[,] existing = { { 1 }, { 0 } };
        double[,] added = { { 1 }, { smallComponent } };

        Assert.AreEqual(expected, NoveltyScore.Compute(residual, existing, added), 1e-12);
    }

    [TestMethod]
    public void NoAddedParametersScoresZero()
    {
        Assert.AreEqual(0, NoveltyScore.Compute([3, 4], new double[2, 0], new double[2, 0]));
    }

    [TestMethod]
    public void AFullExistingColumnSpaceLeavesNoNovelDirection()
    {
        double[,] existing = { { 1, 1 }, { 1, -1 } };
        double[,] added = { { 9 }, { 5 } };

        Assert.AreEqual(0, NoveltyScore.Compute([3, 4], existing, added));
    }

    [TestMethod]
    public void ResidualWithLargeUnrelatedComponentStillExplainsSmallComponent()
    {
        double[,] added = { { 0 }, { 1 } };

        Assert.AreEqual(0.5, NoveltyScore.Compute([double.MaxValue, 1], new double[2, 0], added), 1e-15);
    }

    [TestMethod]
    public void CompensatedProjectionRecoversResidualAfterCancellation()
    {
        double[,] added = { { 1 }, { 1 }, { 1 }, { 1 } };

        Assert.AreEqual(9.0 / 16, NoveltyScore.Compute([1e100, 3, -1e100, 0], new double[4, 0], added));
    }

    [TestMethod]
    public void CancellationSurvivesIntermediateOverflowInProjection()
    {
        double[] residual =
        [
            double.MaxValue, double.MaxValue, double.MaxValue, double.MaxValue,
            double.MaxValue, double.MaxValue, double.MaxValue, 4,
            -double.MaxValue, -double.MaxValue, -double.MaxValue, -double.MaxValue,
            -double.MaxValue, -double.MaxValue, -double.MaxValue, 0,
        ];
        double[,] added = { { 1 }, { 1 }, { 1 }, { 1 }, { 1 }, { 1 }, { 1 }, { 1 }, { 1 }, { 1 }, { 1 }, { 1 }, { 1 }, { 1 }, { 1 }, { 1 } };

        Assert.AreEqual(1.0 / 16, NoveltyScore.Compute(residual, new double[16, 0], added));
    }

    [TestMethod]
    public void AveragingBeforeSquaringKeepsRepresentableScoreFinite()
    {
        double[,] added = { { 1 }, { 0 }, { 0 }, { 0 } };

        double score = NoveltyScore.Compute([2e154, 0, 0, 0], new double[4, 0], added);

        Assert.AreEqual(1, score / 1e308, 1e-15);
    }

    [TestMethod]
    public void ScoreAboveDoubleRangeIsPositiveInfinity()
    {
        double[,] added = { { 1 } };

        Assert.AreEqual(double.PositiveInfinity, NoveltyScore.Compute([1e200], new double[1, 0], added));
    }

    [DataTestMethod]
    [DataRow("residual")]
    [DataRow("existing")]
    [DataRow("added")]
    public void NullInputIsRejected(string name)
    {
        double[]? residual = name == "residual" ? null : [1];
        var existing = name == "existing" ? null : new double[1, 0];
        var added = name == "added" ? null : new double[1, 0];

        var error = Assert.ThrowsException<ArgumentNullException>(() => NoveltyScore.Compute(residual!, existing!, added!));

        Assert.AreEqual(name, error.ParamName);
    }

    [TestMethod]
    public void EmptyTrainingSetIsRejected()
    {
        var error = Assert.ThrowsException<ArgumentException>(() => NoveltyScore.Compute([], new double[0, 0], new double[0, 0]));

        Assert.AreEqual("residual", error.ParamName);
    }

    [TestMethod]
    public void OriginalJacobianRowCountMustMatchResidualEvenWithNoColumns()
    {
        var error = Assert.ThrowsException<ArgumentException>(() => NoveltyScore.Compute([1], new double[2, 0], new double[1, 0]));

        Assert.AreEqual("existing", error.ParamName);
    }

    [TestMethod]
    public void AddedJacobianRowCountMustMatchResidualEvenWithNoColumns()
    {
        var error = Assert.ThrowsException<ArgumentException>(() => NoveltyScore.Compute([1], new double[1, 0], new double[0, 0]));

        Assert.AreEqual("added", error.ParamName);
    }

    [TestMethod]
    public void NonFiniteResidualIsRejectedEvenWithNoAddedColumns()
    {
        var error = Assert.ThrowsException<ArgumentException>(() => NoveltyScore.Compute([double.NaN], new double[1, 0], new double[1, 0]));

        Assert.AreEqual("residual", error.ParamName);
    }

    [TestMethod]
    public void NonFiniteOriginalJacobianIsRejected()
    {
        double[,] existing = { { double.PositiveInfinity } };

        var error = Assert.ThrowsException<ArgumentException>(() => NoveltyScore.Compute([1], existing, new double[1, 0]));

        Assert.AreEqual("existing", error.ParamName);
    }

    [TestMethod]
    public void NonFiniteAddedJacobianIsRejectedEvenWhenOriginalBasisIsFull()
    {
        double[,] existing = { { 1 } };
        double[,] added = { { double.NegativeInfinity } };

        var error = Assert.ThrowsException<ArgumentException>(() => NoveltyScore.Compute([1], existing, added));

        Assert.AreEqual("added", error.ParamName);
    }
}
