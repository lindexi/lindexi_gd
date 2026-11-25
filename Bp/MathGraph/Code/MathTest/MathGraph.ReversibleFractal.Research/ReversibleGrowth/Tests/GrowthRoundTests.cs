using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MathGraph.ReversibleGrowth.Tests;

[TestClass]
public sealed class GrowthRoundTests
{
    [DataTestMethod]
    [DataRow(0.125, 0.250, GrowthOutcome.Committed)]
    [DataRow(0.126, 0.000, GrowthOutcome.HandoffFailed)]
    [DataRow(0.000, 0.251, GrowthOutcome.HandoffFailed)]
    [DataRow(0.250, 0.125, GrowthOutcome.HandoffFailed)]
    [DataRow(double.NaN, 0.000, GrowthOutcome.HandoffFailed)]
    public void ReverseHandoffUsesEachOrderedPortTolerance(double first, double second, GrowthOutcome expected)
    {
        var backend = new Backend(new TrialSetup("A", LeafDirection.Reverse, 3, [first, second], 0.5));

        var result = Run(backend);

        Assert.AreEqual(expected, result.Trials.Single().Outcome);
    }

    [TestMethod]
    public void FailedHandoffNeverReachesTaskTrainingOrValidation()
    {
        var backend = new Backend(new TrialSetup("C", LeafDirection.Forward, 3, [0.5], 0));

        Run(backend);

        CollectionAssert.AreEqual(new[] { "train:baseline", "validate:baseline", "handoff:C" }, backend.Calls);
    }

    [TestMethod]
    public void CandidateTaskTrainingReceivesOnlyTheBudgetLeftAfterHandoff()
    {
        var backend = new Backend(new TrialSetup("C", LeafDirection.Forward, 3, [0.125], 0.5));

        Run(backend);

        CollectionAssert.AreEqual(new long[] { 10, 7 }, backend.TrainingBudgets);
    }

    [TestMethod]
    public void ExhaustedHandoffBudgetDoesNotStartTaskTraining()
    {
        var backend = new Backend(new TrialSetup("C", LeafDirection.Forward, 10, [0.125], 0.5));

        Run(backend);

        CollectionAssert.AreEqual(new long[] { 10 }, backend.TrainingBudgets);
    }

    [TestMethod]
    public void GainEqualToMinimumKeepsTheTrainedBaseline()
    {
        var backend = new Backend(new TrialSetup("C", LeafDirection.Forward, 3, [0], 0.75));

        var result = Run(backend);

        Assert.AreSame(backend.Forks.Single(model => model.Path is null && model.Trained), result.Model);
    }

    [TestMethod]
    public void CommitKeepsTheTrainedCandidateWithMaximumValidationGain()
    {
        var backend = MixedCandidates();

        var result = Run(backend);

        Assert.AreSame(backend.Forks.Single(model => model.Path == "E" && model.Trained), result.Model);
    }

    [TestMethod]
    public void TrialRecordsDistinguishFailedHandoffInsufficientGainAndUnselectedCandidates()
    {
        var backend = MixedCandidates();

        var result = Run(backend);

        CollectionAssert.AreEqual(new[] { GrowthOutcome.HandoffFailed, GrowthOutcome.InsufficientGain,
            GrowthOutcome.NotSelected, GrowthOutcome.Committed }, result.Trials.Select(trial => trial.Outcome).ToArray());
    }

    [TestMethod]
    public void StrategyCostIncludesBaselineFailedHandoffAndEveryTaskTrial()
    {
        var backend = MixedCandidates();

        var result = Run(backend);

        Assert.AreEqual(42L, result.TotalCost);
    }

    [TestMethod]
    public void StrategyCostUsesActualTrainingCostRatherThanAllocatedBudget()
    {
        var backend = new Backend(new TrialSetup("C", LeafDirection.Forward, 3, [0], 0.5)) { UnusedBudget = 1 };

        var result = Run(backend);

        Assert.AreEqual(18L, result.TotalCost);
    }

    [TestMethod]
    public void EveryBranchIncludingTheBaselineForksTheSameCheckpoint()
    {
        var backend = MixedCandidates();
        var checkpoint = new Model(null);

        Run(backend, checkpoint);

        CollectionAssert.AreEqual(Enumerable.Repeat(checkpoint, 5).ToArray(), backend.Checkpoints);
    }

    [TestMethod]
    public void TrialLeavesTheOriginalCheckpointUntrained()
    {
        var backend = MixedCandidates();
        var checkpoint = new Model(null);

        Run(backend, checkpoint);

        Assert.IsFalse(checkpoint.Trained);
    }

    [TestMethod]
    public void InvalidOverBudgetHandoffIsRejected()
    {
        var backend = new Backend(new TrialSetup("C", LeafDirection.Forward, 11, [0], 0.5));

        Assert.ThrowsException<InvalidOperationException>(() => Run(backend));
    }

    private static Backend MixedCandidates() => new(
        new("A", LeafDirection.Reverse, 2, [0, 0.5], 0),
        new("C", LeafDirection.Forward, 3, [0], 0.75),
        new("D", LeafDirection.Forward, 4, [0], 0.5),
        new("E", LeafDirection.Forward, 5, [0.125], 0.25));

    private static GrowthResult<Model> Run(Backend backend, Model? checkpoint = null) =>
        GrowthRound.Run(checkpoint ?? new Model(null), backend, backend.Leaves, 10, [0.125], [0.125, 0.250], 0.25);

    private sealed record TrialSetup(string Path, LeafDirection Direction, long HandoffCost, double[] Errors, double Loss);

    private sealed class Model(string? path)
    {
        internal string? Path { get; } = path;
        internal bool Trained { get; set; }
    }

    private sealed class Backend(params TrialSetup[] trials) : IGrowthBackend<Model>
    {
        internal GrowthLeaf[] Leaves { get; } = trials.Select(t => new GrowthLeaf(t.Path, t.Direction)).ToArray();
        internal List<string> Calls { get; } = [];
        internal List<long> TrainingBudgets { get; } = [];
        internal List<Model> Forks { get; } = [];
        internal List<Model> Checkpoints { get; } = [];
        internal long UnusedBudget { get; init; }

        public Model Fork(Model checkpoint, GrowthLeaf? leaf)
        {
            Checkpoints.Add(checkpoint);
            var copy = new Model(leaf?.Path);
            Forks.Add(copy);
            return copy;
        }

        public HandoffResult FitAndCalibrate(Model checkpoint, Model candidate, GrowthLeaf leaf, long budget)
        {
            Calls.Add($"handoff:{leaf.Path}");
            var trial = trials.Single(t => t.Path == leaf.Path);
            return new(trial.HandoffCost, trial.Errors);
        }

        public long Train(Model model, long budget)
        {
            Calls.Add($"train:{model.Path ?? "baseline"}");
            TrainingBudgets.Add(budget);
            model.Trained = true;
            return budget - UnusedBudget;
        }

        public double ValidationLoss(Model model)
        {
            Calls.Add($"validate:{model.Path ?? "baseline"}");
            return model.Path is null ? 1 : trials.Single(t => t.Path == model.Path).Loss;
        }
    }
}
