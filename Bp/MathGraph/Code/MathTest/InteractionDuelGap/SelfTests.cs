using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace MathGraph.InteractionDuelGap;

internal static class SelfTests
{
    private static readonly JsonSerializerOptions JsonOptions = new() { PropertyNamingPolicy = JsonNamingPolicy.CamelCase };
    private static readonly int[] Seeds = [1163, 1171, 1181, 1187, 1193, 1201, 1213, 1217, 1223, 1229, 1231, 1237, 1249, 1259, 1277, 1279];

    internal static void Run()
    {
        var reports = Analyze(Fixture());
        var shortWarmup = reports[0];
        var longWarmup = reports[1];
        Check(Serialize(reports) == Serialize(Analyze(Fixture(reverse: true))), "Order-independent report");

        var forced = shortWarmup.Seeds[0];
        Check(forced.Group == Decision.HandoffFailedForcedOperator && forced.FixedExpansionFellBack
            && forced.SelectedFixed.Deployment == "LocalOperator" && forced.Duel.DeployedTaskUpdates == 496
            && forced.Duel.CommittedBeforeFollowup == 59136 && forced.Test.P == 2 && forced.Test.R == 1, "Forced operator, paid fallback and constrained regret");
        var qualified = shortWarmup.Seeds[1];
        Check(qualified.HandoffPassed && qualified.DecisionTie && qualified.Group == Decision.QualifiedSelectedOperator
            && qualified.Test.K == 1 && qualified.Test.R == 0 && qualified.Test.G == 1
            && qualified.Validation.K == -1 && qualified.Validation.R == 0 && qualified.Validation.G == -1,
            "Pilot tie uses operator and same-action gaps can have either sign");
        Check(qualified.Duel.DeployedTaskUpdates == 434 && qualified.Duel.ChargedTaskUpdates == 466
            && qualified.Duel.ActualCost == 269730, "Both pilots charged with only one deployed");
        var wrong = longWarmup.Seeds[0];
        Check(wrong.Group == Decision.QualifiedSelectedExpansion && wrong.Test.P == 2 && wrong.Test.K == -0.5
            && wrong.Test.R == 1 && wrong.Test.G == 0.5 && wrong.SelectedFixed.DeployedTaskUpdates == 281
            && wrong.Duel.DeployedTaskUpdates == 168, "Wrong selection and signed split");
        Check(shortWarmup.Overall.Test.FixedActionTies == 14 && shortWarmup.Overall.Test.KZero == 15, "Exact fixed-action ties and zero counts");
        var empty = shortWarmup.Groups.Single(x => x.Group == Decision.QualifiedSelectedExpansion);
        Check(empty.Test.N == 0 && empty.Test.K == new Statistic(0, null, null, 0)
            && empty.Validation.G == new Statistic(0, null, null, 0), "Empty group semantics");
        Check(shortWarmup.Groups.Single(x => x.Group == Decision.HandoffFailedForcedOperator).Test.R.ContributionToCheckpointMean == 1.0 / 16,
            "Group contribution uses checkpoint denominator");

        Reject(() => GapAnalysis.CheckIdentity(1, 2, 4), "broken identity");
        Reject(() => GapAnalysis.CheckIdentity(1, -1, 0), "negative regret");
        Reject(() => Analyze(Change(root => root["configuration"]!["task"] = "ridge")), "wrong task");
        Reject(() => Analyze(Change(root => root["checkpoints"]!.AsArray().RemoveAt(1))), "missing checkpoint");
        Reject(() => Analyze(Change(root => root["checkpoints"]!.AsArray().Add(root["checkpoints"]![0]!.DeepClone()))), "duplicate checkpoint");
        Reject(() => Analyze(Change(root => Rows(root).RemoveAt(0))), "missing seed");
        Reject(() => Analyze(Change(root => Rows(root)[0]!["seed"] = Seeds[1])), "duplicate seed");
        Reject(() => Analyze(Change(root => Rows(root)[0]!["warmupUpdates"] = 256)), "wrong row checkpoint");
        Reject(() => Analyze(Change(root => Rows(root)[0]!["handoffPassed"] = true)), "false eligibility");
        Reject(() => Analyze(Change(root => Rows(root)[0]!["operatorPilotMse"] = 0)), "forced candidate pilot");
        Reject(() => Analyze(Change(root => Rows(root)[1]!["operatorPilotMse"] = null)), "missing qualified pilot value");
        Reject(() => Analyze(Change(root => Rows(root)[1]!["operatorPilotMse"] = 3)), "decision ignoring pilot scores");
        Reject(() => Analyze(Change(root => Rows(root)[1]!["decisionTie"] = false)), "wrong tie flag");
        Reject(() => Analyze(Change(root => Rows(root)[0]!["fixedExpansion"]!["deployment"] = "ExpandedE")), "failed expansion did not fall back");
        Reject(() => Analyze(Change(root => Rows(root)[1]!["duel"]!["deployment"] = "ExpandedE")), "deployment ignores selection");
        Reject(() => Analyze(Change(root => Rows(root)[0]!["duel"]!["cost"]!["actualCost"] = 0)), "incorrect actual cost");
        Reject(() => Analyze(Change(root => Rows(root)[0]!["duel"]!["validationMse"] = -1)), "negative loss");
        Reject(() => Analyze(Change(root => Rows(root)[0]!["duel"]!.AsObject().Remove("validationMse"))), "missing holdout");
        Reject(() => Analyze(Change(root => root["checkpoints"]![0]!["test"]!["primary"]!["duelMinusFixedOperator"]!["ties"] = 0)), "wrong archive count");
        Reject(() => Analyze(Change(root => root["checkpoints"]![0]!["test"]!["primary"]!["duelMinusFixedExpansion"]!["meanDifference"] = 0.5)), "wrong archive value");
        Reject(() => Analyze("{\"extra\":1e400," + Fixture()[1..]), "nonfinite number");
        Reject(() => Analyze("{\"configuration\":{}," + Fixture()[1..]), "duplicate JSON member");
    }

    private static CheckpointGap[] Analyze(string json) => Archive.Read(Encoding.UTF8.GetBytes(json)).Select(GapAnalysis.Analyze).ToArray();
    private static JsonArray Rows(JsonNode root) => root["checkpoints"]![0]!["seeds"]!.AsArray();
    private static string Serialize<T>(T value) => JsonSerializer.Serialize(value, JsonOptions);

    private static string Change(Action<JsonNode> mutate)
    {
        var root = JsonNode.Parse(Fixture()) ?? throw new InvalidOperationException("Invalid fixture.");
        mutate(root);
        return root.ToJsonString();
    }

    private static void Check(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException($"Self-test failed: {label}.");
    }

    private static void Reject(Action action, string label)
    {
        try { action(); }
        catch (JsonException) { return; }
        throw new InvalidOperationException($"Self-test accepted {label}.");
    }

    private static string Fixture(bool reverse = false) => Serialize(new
    {
        configuration = new
        {
            task = "interaction", fixedPoint = "E", budgetPerStrategy = 270000, pilotLimitPerCandidate = 83072,
            batchSize = 16, portRmseThreshold = 0.1, localUpdates = 128, rootParameters = 24, operatorParameters = 25,
            expansionParameters = 44, handoff = new { samples = 96 }, decision = new { samples = 32 }
        },
        checkpoints = (reverse ? new[] { 256, 64 } : [64, 256]).Select(warmup =>
        {
            var late = warmup == 256;
            return new
            {
                warmupUpdates = warmup,
                selections = new { handoffFailedForcedOperator = late ? 0 : 1, qualified = late ? 16 : 15,
                    qualifiedSelectedExpansion = late ? 1 : 0, qualifiedSelectedOperator = 15, pilotDecisionTies = 15 },
                test = new
                {
                    primary = new
                    {
                        duelMinusFixedOperator = new PairSummary(16, late ? 1.5 / 16 : 1.0 / 16, 0, 0, late ? 14 : 15, late ? 2 : 1),
                        duelMinusFixedExpansion = new PairSummary(16, late ? -0.5 / 16 : 1.0 / 16, 0, late ? 1 : 0, 15, late ? 0 : 1)
                    }
                },
                seeds = (reverse ? Seeds.Reverse() : Seeds).Select(seed => Row(seed, warmup))
            };
        })
    });

    private static object Row(int seed, int warmup)
    {
        var forced = seed == Seeds[0] && warmup == 64;
        var chooseExpansion = seed == Seeds[0] && warmup == 256;
        var changes = seed == Seeds[1];
        var testQ = forced ? 2 : 1;
        var testX = chooseExpansion || changes ? 2 : 1;
        var testD = forced || changes ? 2 : chooseExpansion ? 1.5 : 1;
        return new
        {
            seed, warmupUpdates = warmup, portRmse = forced ? 0.2 : 0.1, handoffPassed = !forced,
            duelDecision = forced ? "HandoffFailedForcedOperator" : chooseExpansion ? "QualifiedSelectedExpansion" : "QualifiedSelectedOperator",
            expansionPilotMse = forced ? (double?)null : chooseExpansion ? 1 : 2,
            operatorPilotMse = forced ? (double?)null : 2,
            @continue = Arm("Root", 24, 0, 661, 0, 3, 3),
            fixedOperator = Arm("LocalOperator", 25, 0, 635, 0, testQ, changes ? 2 : testQ),
            fixedExpansion = forced ? Arm("Root", 24, 0, 516, 1, testX, testX) : Arm("ExpandedE", 44, 0, 281, 1, testX, changes ? 3 : testX),
            duel = forced ? Arm("LocalOperator", 25, 0, 496, 1, testD, testD)
                : chooseExpansion ? Arm("ExpandedE", 44, 32, 136, 2, testD, testD)
                : Arm("LocalOperator", 25, 195, 239, 2, testD, changes ? 1 : testD),
            postHocFixedActions = forced ? null : new { fullBudgetTestWinner = testX == testQ ? "Tie" : "Operator", matchesDecision = testX == testQ ? (bool?)null : !chooseExpansion },
            decisionTie = !forced && !chooseExpansion
        };
    }

    private static object Arm(string deployment, int parameters, int start, int updates, int charges, double test, double validation)
    {
        var committed = charges == 2 ? 168155 : charges == 1 ? 59136 : 0;
        var charged = updates + (charges == 2 ? 227 : 0);
        var actual = committed + updates * parameters * 17;
        return new
        {
            deployment,
            cost = new
            {
                limit = 270000,
                handoff = charges == 0 ? null : new { traceCost = 4608, localUpdates = 128, localTrainingCost = 52224, portEvaluationCost = 2304, total = 59136 },
                pilot = charges != 2 ? null : new { limitPerCandidate = 83072, expansion = Segment(44, 0, 32),
                    @operator = Segment(25, 0, 195), decisionSamples = 32, expansionEvaluationCost = 1408,
                    operatorEvaluationCost = 800, evaluationCost = 2208, total = 109019 },
                followup = Segment(parameters, start, updates),
                expansionPilotCostIncludingHandoff = charges == 2 ? (int?)83072 : null,
                expansionPilotRemainder = charges == 2 ? (int?)0 : null,
                operatorPilotRemainder = charges == 2 ? (int?)197 : null,
                committedBeforeFollowup = committed,
                budgetBeforeFollowup = 270000 - committed,
                chargedTaskUpdates = charged,
                chargedUpdatesIncludingLocal = charged + (charges == 0 ? 0 : 128),
                deployedTaskUpdates = start + updates,
                actualCost = actual,
                remainder = 270000 - actual
            },
            testMse = test,
            validationMse = validation
        };
    }

    private static object Segment(int parameters, int start, int updates) => new
    {
        parameters, startUpdate = start, updates, unitCost = parameters * 17, endUpdateExclusive = start + updates, cost = updates * parameters * 17
    };
}
