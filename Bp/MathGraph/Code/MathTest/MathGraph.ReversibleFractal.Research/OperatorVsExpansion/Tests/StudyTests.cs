using System.Text.Json;
using MathGraph.StructureSelection;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MathGraph.OperatorVsExpansion.Tests;

[TestClass]
public sealed class StudyTests
{
    private readonly Lazy<Study> run = new(Experiment.Run);
    private Study Study => run.Value;

    [TestMethod]
    public void ScoringResidualIsTargetMinusPredictionInSampleOrder()
    {
        Assert.AreEqual(0d, DerivativeAudit.Run().Residual);
    }

    [DataTestMethod]
    [DataRow("existing")]
    [DataRow("added")]
    [DataRow("expanded")]
    public void AnalyticPredictionDerivativeMatchesCentralDifferences(string derivative)
    {
        var errors = DerivativeAudit.Run();
        double actual = derivative switch
        {
            "existing" => errors.ExistingJacobian,
            "added" => errors.AddedJacobian,
            "expanded" => errors.ExpandedGradient,
            _ => throw new ArgumentOutOfRangeException(nameof(derivative))
        };
        Assert.IsTrue(actual < 1e-8, $"{derivative}: {actual:R}");
    }

    [DataTestMethod]
    [DataRow("C", "A:0>C:0,A:1>D:0,B:0>C:1,B:1>D:1,C:0>E:0,D:0>E:1")]
    [DataRow("A", "C:0>A:0,D:0>A:1,C:1>B:0,D:1>B:1,E:0>C:0,E:1>D:0")]
    public void ExpansionPreservesOrderedInternalPorts(string parent, string expected)
    {
        string prefix = parent + "/";
        var edges = FivePointGraph.Create().Expand(parent).Edges.Where(e => e.From.Vertex.StartsWith(prefix, StringComparison.Ordinal)
            && e.To.Vertex.StartsWith(prefix, StringComparison.Ordinal));
        string actual = string.Join(",", edges.Select(e => $"{e.From.Vertex[^1]}:{e.From.Index}>{e.To.Vertex[^1]}:{e.To.Index}"));
        Assert.AreEqual(expected, actual);
    }

    [DataTestMethod]
    [DataRow("C", "A:0>C/A:0,B:0>C/B:0,C/E:0>E:0")]
    [DataRow("A", "A/A:0>C:0,A/B:0>D:0,S0:0>A/E:0")]
    public void ExpansionReconnectsTheOrderedBoundary(string parent, string expected)
    {
        string prefix = parent + "/";
        var boundary = FivePointGraph.Create().Expand(parent).Edges.Where(e => e.From.Vertex.StartsWith(prefix, StringComparison.Ordinal)
            != e.To.Vertex.StartsWith(prefix, StringComparison.Ordinal));
        string actual = string.Join(",", boundary.Select(e => $"{e.From.Vertex}:{e.From.Index}>{e.To.Vertex}:{e.To.Index}"));
        Assert.AreEqual(expected, actual);
    }

    [DataTestMethod]
    [DataRow("updates")]
    [DataRow("budget")]
    public void ZeroCoefficientsPreservePredictionsWithinEachTopology(string protocol)
    {
        var deltas = Study.Trials.SelectMany(t => new[]
        {
            For(t, protocol + "/root-operator").InitialDriftRmse,
            For(t, protocol + "/root-operator").InitialValidationMse - For(t, protocol + "/root-base").InitialValidationMse,
            For(t, protocol + "/expanded-operator").InitialDriftRmse - For(t, protocol + "/expanded-base").InitialDriftRmse,
            For(t, protocol + "/expanded-operator").InitialValidationMse - For(t, protocol + "/expanded-base").InitialValidationMse
        });
        Assert.AreEqual(0d, deltas.Max(delta => Math.Abs(delta)));
    }

    [TestMethod]
    public void EachTaskSeedPairCoversBothDirectionsAndAllFourFixedUpdateArms()
    {
        var pairs = Study.Trials.GroupBy(t => (t.Task, t.Seed)).ToArray();
        Assert.AreEqual(24, pairs.Count(g => g.Select(t => t.Direction).SequenceEqual(new[] { "forward", "reverse" }) &&
            g.All(t => t.Results.Count(r => r.Arm.StartsWith("updates/", StringComparison.Ordinal) &&
                r.Updates == Study.FixedUpdates) == 4)));
    }

    [TestMethod]
    public void ExpansionPerturbsInitialPredictionsAndAllFiveChildrenReceiveTraining()
    {
        var expanded = Study.Trials.SelectMany(t => t.Results.Where(r => r.ExpansionPoint is not null));
        Assert.IsTrue(expanded.All(r => r is { Leaves: 9, Edges: 15, UpdatedChildren: 5, InitialDriftRmse: > 1e-6 }));
    }

    [TestMethod]
    public void TheOnlyOperatorChangeUsesOneTrainableCoefficientPerOrderedOutput()
    {
        var graph = FivePointGraph.Create();
        Assert.IsTrue(Study.Trials.All(t =>
        {
            var root = For(t, "updates/root-operator");
            var grown = For(t, "updates/expanded-operator");
            string child = t.RandomPoint + "/C";
            return root.OperatorPoint == t.RandomPoint && grown.OperatorPoint == child &&
                root.QuadraticCoefficients == graph.Leaves.Single(l => l.Id == t.RandomPoint).Outputs &&
                grown.QuadraticCoefficients == graph.Expand(t.RandomPoint).Leaves.Single(l => l.Id == child).Outputs &&
                root.UpdatedCoefficients == root.QuadraticCoefficients && grown.UpdatedCoefficients == grown.QuadraticCoefficients &&
                root.Parameters - root.QuadraticCoefficients == 24 && grown.Parameters - grown.QuadraticCoefficients == 44;
        }));
    }

    [TestMethod]
    public void ScoreSelectsTheBestLegalPointWithinTheRandomComparatorsDirection()
    {
        Assert.IsTrue(Study.Trials.All(t =>
        {
            var legal = FivePointGraph.Create().Leaves.Where(l => (l.Inputs == 2) == (t.Direction == "forward")).Select(l => l.Id);
            var expected = t.Scores.OrderByDescending(s => s.Score).ThenBy(s => s.Point, StringComparer.Ordinal).First();
            return t.Scores.Select(s => s.Point).SequenceEqual(legal) && legal.Contains(t.RandomPoint) &&
                t.Scores.All(s => double.IsFinite(s.Score)) && t.ScoredPoint == expected.Point;
        }));
    }

    [TestMethod]
    public void PaidSearchAndFreeBaselinesSpendTheirAllowanceToTheLastWholeBatch()
    {
        var comparisons = Study.Trials.SelectMany(t => t.Results.Where(r => r.Arm.StartsWith("budget/", StringComparison.Ordinal)
            || r.Arm is "search/base" or "search/random" or "search/scored"));
        Assert.IsTrue(comparisons.All(r =>
        {
            long budget = r.Arm.StartsWith("budget/", StringComparison.Ordinal) ? Study.FactorialBudget : Study.SearchBudget;
            return budget - r.TotalCost >= 0 && budget - r.TotalCost < (Study.BatchSize + 1) * r.Parameters &&
                (r.Arm == "search/scored" ? r.SelectionCost > 0 : r.SelectionCost == 0);
        }));
    }

    [DataTestMethod]
    [DataRow("forward", 182976)]
    [DataRow("reverse", 132768)]
    public void SearchChargesAllCandidateScoresAndTheJacobian(string direction, int expected)
    {
        var costs = Study.Trials.Where(t => t.Direction == direction).Select(t => t.JacobianCost + t.NoveltyCost).Distinct().ToArray();
        Assert.AreEqual((long)expected, costs.Single());
    }

    [TestMethod]
    public void SearchSeparatesCostOfSelectionFromEffectOfPointChoice()
    {
        var comparisons = Study.Trials.Select(t => (Trial: t, Scored: For(t, "search/scored"),
            Random: For(t, "search/random"), Matched: For(t, "search/random-matched-updates")));
        Assert.IsTrue(comparisons.All(c => c.Scored.SelectionCost == c.Trial.JacobianCost + c.Trial.NoveltyCost &&
            c.Scored.Updates < c.Random.Updates && c.Scored.Updates == c.Matched.Updates && c.Matched.SelectionCost == 0));
    }

    [TestMethod]
    public void MatchingPointsAndUpdateCountsYieldIdenticalHeldOutPredictionsInAggregate()
    {
        var matches = Study.Trials.Where(t => t.RandomPoint == t.ScoredPoint).ToArray();
        Assert.IsTrue(matches.Length > 0 && matches.All(t =>
            For(t, "search/scored").TestMse == For(t, "search/random-matched-updates").TestMse));
    }

    [TestMethod]
    public void WinnersFollowValidationLossWithIndependentFiniteTestResults()
    {
        Assert.IsTrue(Study.Trials.All(t => t.Results.All(r => double.IsFinite(r.TestMse) && double.IsFinite(r.ValidationMse)) &&
            For(t, t.FixedUpdateValidationWinner).ValidationMse == Min(t, "updates/") &&
            For(t, t.FactorialBudgetValidationWinner).ValidationMse == Min(t, "budget/") &&
            For(t, t.SearchValidationWinner).ValidationMse == Min(t, "search/")));
    }

    [TestMethod]
    public void StudyIsDeterministic()
    {
        using var report = new StringWriter();
        StudyReport.Write(Study, report);
        Console.Write(report.ToString());
        Assert.AreEqual(JsonSerializer.Serialize(Study), JsonSerializer.Serialize(Experiment.Run()));
    }

    private static Result For(Trial trial, string arm) => trial.Results.Single(r => r.Arm == arm);
    private static double Min(Trial trial, string prefix) => trial.Results.Where(r => r.Arm.StartsWith(prefix, StringComparison.Ordinal) &&
        r.Arm != "search/random-matched-updates").Min(r => r.ValidationMse);
}
