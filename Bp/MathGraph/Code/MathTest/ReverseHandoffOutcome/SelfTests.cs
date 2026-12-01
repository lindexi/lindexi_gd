namespace MathGraph.ReverseHandoffOutcome;

internal static class SelfTests
{
    internal static void Run()
    {
        OrderedPorts();
        ArchivedRegressionAndFallback();
        BudgetAndThreshold();
        EqualWeightDoesNotSelectLeaf();
        ValidationUsesStrictImprovement();
        TestIsolation();
        Console.WriteLine("Self-test passed: ordered ports, archived RMSE anchors, fallback weights and costs, equal A/B, validation ties and test isolation.");
    }

    private static void OrderedPorts()
    {
        var root = FivePointGraph.Create();
        var reverse = FivePointGraph.Template("", false);
        Require(reverse.Inputs.SequenceEqual(new Port[] { new("E", 0) }) &&
            reverse.Outputs.SequenceEqual(new Port[] { new("A", 0), new("B", 0) }), "Reverse boundary order.");
        foreach (string leaf in new[] { "A", "B" })
        {
            var expanded = root.Expand(leaf);
            Require(expanded.Leaves.Count == 9 && expanded.Edges.Count == 15 && expanded.Leaves.All(l => l.Id != leaf),
                "Replace the parent with five real children.");
            var originalEdges = root.Edges.Where(edge => edge.From.Vertex == leaf).OrderBy(edge => edge.From.Index).ToArray();
            Require(expanded.Edges.Contains(new(new(leaf + "/A", 0), originalEdges[0].To)) &&
                expanded.Edges.Contains(new(new(leaf + "/B", 0), originalEdges[1].To)), "Reverse splice order.");
        }

        var checkpoint = Network.Create(11);
        var original = checkpoint.Graph.Leaves.Single(leaf => leaf.Id == "A");
        var local = checkpoint.Expand("A", 11).ExtractChildren(original);
        // Asymmetric weights make an internal port swap visible in the ordered outputs.
        foreach (var child in reverse.Leaves)
        {
            var weights = local.ParametersAt("A/" + child.Id);
            weights.Clear();
            int p = 0;
            for (int o = 0; o < child.Outputs; o++)
            {
                for (int i = 0; i < child.Inputs; i++) weights[p++] = i == 0 ? 1 : 10;
                weights[p++] = child.Id[0] - 'A' + 1 + 100 * o;
                p++;
            }
        }
        Require(local.PredictPorts([1]).SequenceEqual(new double[] { 1110, 2211 }), "Ordered reverse predictions.");
        Require(Experiment.PortRmse(local, [new([1], [1112, 2207])]) == new PortErrors(2, 4), "Ordered RMSE.");
    }

    private static void ArchivedRegressionAndFallback()
    {
        // ReverseHandoffBudget/results/reverse.json: independent arms must reproduce the archived checkpoints.
        var bothPass = Experiment.Decide("affine", 131);
        Check(bothPass.A.Short.Plan, 0.05692938274220257, 0.015062684271002253, true);
        Check(bothPass.A.Long.Plan, 0.034949725787150256, 0.013555999511469876, true);
        Check(bothPass.B.Short.Plan, 0.01398011411595139, 0.06463901974426044, true);
        Check(bothPass.B.Long.Plan, 0.007978066264058246, 0.010277855820036737, true);

        var shortFails = Experiment.Decide("affine", 137);
        Check(shortFails.B.Short.Plan, 0.01522482116222882, 0.2510809210852722, false);
        Check(shortFails.B.Long.Plan, 0.01354157165419942, 0.0036910165021162345, true);
        var fallback = shortFails.B.Short;
        Require(fallback.Plan.Candidate.Action == TaskAction.ChargedFallback &&
            fallback.Plan.Candidate.Cost == new TrainingCost(120256, 24, 408, 367, 149736, 269992, 8), "Charged fallback accounting.");
        Require(fallback.Model.Graph.Leaves.Count == 5, "Discard the expanded copy on failure.");
        var train = Experiment.Data("affine", Experiment.TrainSize, new(137, Experiment.TrainDomain));
        var expected = Experiment.CreateCheckpoint(137, train);
        expected.Train(train, Experiment.Batches(137, Experiment.TaskBatchDomain, 367), Experiment.BatchSize, 367, Experiment.Rate);
        Require(expected.Weights.SequenceEqual(fallback.Model.Weights), "Failure restarts from the checkpoint on the task-batch prefix.");
        Require(!shortFails.ContinueModel.Weights.SequenceEqual(fallback.Model.Weights), "Paid failure cannot use the full continuation.");
        Require(shortFails.B.Long.Model.Graph.Leaves.All(leaf => leaf.Id != "B"), "Passing arm really expands.");

        static void Check(ArmPlan arm, double port0, double port1, bool pass)
        {
            Require(Math.Abs(arm.Port0Rmse - port0) < 1e-12 && Math.Abs(arm.Port1Rmse - port1) < 1e-12 && arm.HandoffPassed == pass,
                $"Archived {arm.LocalUpdates}-step RMSE and pass status.");
        }
    }

    private static void BudgetAndThreshold()
    {
        Require(Experiment.HandoffCost(128, 24, 26) == 63680, "Archived 128-step cost.");
        long shortCost = Experiment.HandoffCost(256, 24, 26);
        long longCost = Experiment.HandoffCost(512, 24, 26);
        Require(TrainingCost.WithinBudget(shortCost, 44) == new TrainingCost(120256, 44, 748, 200, 149600, 269856, 144), "256 pass budget.");
        Require(TrainingCost.WithinBudget(longCost, 44) == new TrainingCost(233408, 44, 748, 48, 35904, 269312, 688), "512 pass budget.");
        Require(TrainingCost.WithinBudget(longCost, 24) == new TrainingCost(233408, 24, 408, 89, 36312, 269720, 280), "512 failure budget.");
        Require(TrainingCost.WithinBudget(0, 24) == new TrainingCost(0, 24, 408, 661, 269688, 269688, 312), "Full continuation budget.");
        Require(new PortErrors(0.10, 0.10).Pass, "Gate is inclusive.");
        Require(!new PortErrors(Math.BitIncrement(0.10), 0.10).Pass && !new PortErrors(0.10, Math.BitIncrement(0.10)).Pass,
            "Either port over threshold fails.");
    }

    private static void EqualWeightDoesNotSelectLeaf()
    {
        var cost = TrainingCost.WithinBudget(0, 24);
        var trial = new TrialPlan(TaskAction.FullBudgetContinue, 1, cost);
        var choice = Experiment.ChooseOnValidation(trial, trial);
        var plan = new ArmPlan(256, 0, 0, true, trial, choice);
        var a = new LeafOutcome("A", new(plan, 2, 8), new(plan with { LocalUpdates = 512 }, 8, 6));
        var b = new LeafOutcome("B", new(plan, 6, 4), new(plan with { LocalUpdates = 512 }, 2, 4));
        var expected = new SeedMetrics(4, 5, 3, 1, 1, 2, 6, 5);
        Require(Experiment.EqualWeight(a, b, 3) == expected && Experiment.EqualWeight(b, a, 3) == expected,
            "Neither a winning leaf nor a winning duration can replace fixed equal A/B weights.");
    }

    private static void ValidationUsesStrictImprovement()
    {
        var continuation = new TrialPlan(TaskAction.FullBudgetContinue, 1, TrainingCost.WithinBudget(0, 24));
        var candidate = new TrialPlan(TaskAction.ChargedFallback, 1, TrainingCost.WithinBudget(120256, 24));
        var tie = Experiment.ChooseOnValidation(candidate, continuation);
        Require(tie == new ValidationPlan(ValidationChoice.Continue, TaskAction.FullBudgetContinue, 1, 539680, 320),
            "Tie continues and charges both trials.");
        var selected = Experiment.ChooseOnValidation(candidate with { ValidationMse = 0.5 }, continuation);
        Require(selected == new ValidationPlan(ValidationChoice.Candidate, TaskAction.ChargedFallback, 0.5, 539680, 320),
            "A strictly better paid fallback can win the diagnostic and still charges both trials.");
        Require(Experiment.ChooseOnValidation(candidate with { ValidationMse = 2 }, continuation) == tie,
            "Worse candidate continues.");
    }

    private static void TestIsolation()
    {
        var run = Experiment.Freeze(["affine", "ridge"], [223, 227]);
        var plans = run.Plans.ToArray();
        int generated = 0;
        var first = run.Evaluate((task, seed) =>
        {
            Require(run.Plans.Count == 4 && run.Plans.All(pair => pair.A.Short.Validation is not null && pair.B.Long.Validation is not null),
                "All validation plans must precede the first test request.");
            generated++;
            return Experiment.TestData(task, seed);
        });
        var changed = run.Evaluate((task, seed) => Experiment.TestData(task, seed).Select(s => s with { Y = s.Y + 10 }).ToArray());
        Require(generated == 4 && plans.SequenceEqual(run.Plans), "Test data never updates plans.");
        for (int i = 0; i < plans.Length; i++)
        {
            var before = first[i];
            var after = changed[i];
            Require(before.FullBudgetContinue == plans[i].FullBudgetContinue && before.FullBudgetContinue == after.FullBudgetContinue &&
                before.EqualWeight.FullBudgetContinueMse != after.EqualWeight.FullBudgetContinueMse, "Test perturbation changes only outcomes.");
            Check(before.A.Short, after.A.Short, plans[i].A.Short, after.EqualWeight.FullBudgetContinueMse);
            Check(before.A.Long, after.A.Long, plans[i].A.Long, after.EqualWeight.FullBudgetContinueMse);
            Check(before.B.Short, after.B.Short, plans[i].B.Short, after.EqualWeight.FullBudgetContinueMse);
            Check(before.B.Long, after.B.Long, plans[i].B.Long, after.EqualWeight.FullBudgetContinueMse);
        }

        var model = Network.Create(223);
        var cost = TrainingCost.WithinBudget(0, 24);
        var candidate = new TrialPlan(TaskAction.Expanded, 0, cost);
        var control = new TrialPlan(TaskAction.FullBudgetContinue, 1, cost);
        var plan = new ArmPlan(256, 0, 0, true, candidate, Experiment.ChooseOnValidation(candidate, control));
        var outcome = new Experiment.FrozenArm(plan, model).Evaluate([new(0, 0, 10)], 0);
        Require(outcome.TestMse > 0 && outcome.ValidationSelectedTestMse == outcome.TestMse,
            "Keep the validation winner even when the test favors continuation.");

        static void Check(ArmOutcome before, ArmOutcome after, ArmPlan plan, double continueMse)
        {
            Require(before.Plan == plan && after.Plan == plan && before.TestMse != after.TestMse &&
                after.ValidationSelectedTestMse == (plan.Validation.Choice == ValidationChoice.Candidate ? after.TestMse : continueMse),
                "Frozen arm selection never consults test outcomes.");
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
