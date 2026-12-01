namespace MathGraph.RidgeUpstreamProbe;

internal static class SelfTests
{
    internal static void Run()
    {
        RuleAndRanks();
        MaskAndGradient();
        ProbesAndFreshDeployment();
        BudgetAndFallback();
        OldAnchors();
        ReportInvariants();
    }

    private static void RuleAndRanks()
    {
        var fit = new ProbeSample[32];
        fit[0] = new(1, 3);
        fit[1] = new(2, 6);
        var decision = new ProbeSample[32];
        decision[0] = new(1, 3);
        decision[1] = new(2, 7);
        Check(Probe.Fit(fit, decision) == new Signal(58.0 / 32, 1.0 / 32, 3), "Closed form uses separate fit and decision sets");
        Array.Clear(fit);
        fit[0] = new(1e-13, 1);
        Check(Probe.Fit(fit, decision).ClosedFormCoefficient == 0, "Original denominator floor");
        Check(new Signal(Signal.Epsilon, 0) is { S: null, Selection: Choice.Expand }, "Baseline floor excludes and defaults to expand");
        Check(new Signal(1, 0.95).Selection == Choice.Expand, "Exactly 5 percent is insufficient");
        Check(new Signal(1, Math.BitDecrement(0.95)).Selection == Choice.Quadratic, "Strictly over 5 percent selects quadratic");
        Check(RankSummary.Spearman([1, 1, 3], [0, 1, 2]) is double tied && Near(tied, Math.Sqrt(3) / 2), "Average rank under ties");
        Check(RankSummary.Spearman([1, 1], [0, 1]) is null && RankSummary.Spearman([1, 2], [0, 0]) is null &&
            RankSummary.Spearman([1], [2]) is null, "Undefined ranks remain null");
        Check(PairSummary.Create([-3, -2, 0, 1]) == new PairSummary(4, -1, -1, 2, 1, 1), "Paired sign, median, and exact ties");
    }

    private static void MaskAndGradient()
    {
        var model = Network.Create(941).Fork(quadraticE: true);
        Check(model.ParameterCount == 25 && BitConverter.DoubleToInt64Bits(model.Weights[^1]) == 0, "Quadratic starts at positive zero");
        model.Weights[^1] = 0.4;
        model.Weights[2] = -0.0;
        var before = model.Weights.ToArray();
        Sample[] data = [new(0.6, -0.3, 1e5), new(-0.8, 0.4, 2e5)];
        int[] batch = [0, 1, 1, 0];
        var gradient = new double[25];
        model.TaskGradient(data, batch, gradient);
        Check(gradient.All(g => Math.Abs(g) > 1e-4), "Test exercises nonzero entries for all 25 gradients, including frozen entries");
        const double delta = 1e-6;
        for (int i = 0; i < gradient.Length; i++)
        {
            model.Weights[i] = before[i] + delta;
            double plus = LossWithoutConstant();
            model.Weights[i] = before[i] - delta;
            double minus = LossWithoutConstant();
            model.Weights[i] = before[i];
            double numerical = (plus - minus) / (2 * delta);
            Check(Math.Abs(gradient[i] - numerical) < 2e-6 * Math.Max(1, Math.Abs(numerical)), $"Full gradient index {i}");
        }

        var cOnly = model.Fork();
        var joint = model.Fork();
        cOnly.Train(data, batch, batch.Length, Experiment.Rate, TrainMask.COnly);
        joint.Train(data, batch, batch.Length, Experiment.Rate, TrainMask.UpstreamAndC);
        Check(BitsEqual(cOnly.Weights[..24], before.AsSpan(0, 24)), "C-only freezes all 24 original parameters bitwise");
        Check(BitsEqual(joint.Weights[20..24], before.AsSpan(20, 4)), "Joint freezes original E's W,b,a bitwise");
        Verify(cOnly, i => i == 24);
        Verify(joint, i => i < 20 || i == 24);

        double LossWithoutConstant() => batch.Average(i =>
        {
            double prediction = model.Predict(data[i]);
            return prediction * (prediction - 2 * data[i].Y);
        });

        void Verify(Network result, Func<int, bool> active)
        {
            var activeGradient = gradient.Where((_, i) => active(i)).ToArray();
            double norm = Math.Sqrt(activeGradient.Sum(g => g * g));
            Check(norm > Experiment.Clip && norm < Math.Sqrt(gradient.Sum(g => g * g)), "Mask changes the norm on a clipped update");
            double scale = Experiment.Rate / (norm / Experiment.Clip);
            for (int i = 0; i < gradient.Length; i++)
                if (active(i))
                    Check(result.Weights[i] != before[i] && Near(result.Weights[i], before[i] - scale * gradient[i]),
                        $"Active parameter {i} uses the masked L2 norm");
        }
    }

    private static void ProbesAndFreshDeployment()
    {
        const int seed = 941;
        var train = Experiment.Data(seed, Experiment.TrainDomain, Experiment.TrainSize);
        var decision = Experiment.Data(seed, Experiment.DecisionDomain, Probe.SampleCount);
        var calibration = Experiment.Data(seed, Experiment.CalibrationDomain, Experiment.CalibrationSize);
        var warmup = Experiment.Batches(seed, Experiment.WarmupDomain, 64);
        var batches = Experiment.Batches(seed, Probe.ShortBatchDomain, Probe.ShortUpdates);
        var task = Experiment.Batches(seed, Experiment.TaskDomain, 661);
        var domain33 = new RandomStream(seed, 33);
        Check(batches.SequenceEqual(Enumerable.Range(0, 256).Select(_ => domain33.Index(96))) && batches.Max() == 95 &&
            batches.Distinct().Count() < batches.Length && !batches.SequenceEqual(task.Take(256)), "Ordered domain-33 draws with replacement from all training samples");
        var root = Network.Create(seed);
        root.Train(train, warmup, Experiment.BatchSize, Experiment.Rate);
        var before = root.Weights.ToArray();
        var results = Probe.Measure(root, train, decision, batches);
        Check(BitsEqual(root.Weights, before), "Both short-trained models and the closed-form probe leave the checkpoint weights intact");
        Check(results.COnly.B == results.Joint.B && Near(results.COnly.B, results.ClosedForm.B), "Identical decision samples and baseline");
        var cOnly = Replay(TrainMask.COnly);
        var joint = Replay(TrainMask.UpstreamAndC);
        Check(results.COnly.F == Experiment.Mse(cOnly, decision) && results.Joint.F == Experiment.Mse(joint, decision),
            "Both short probes replay exactly the same batch ordering for 16 updates");

        var deployed = Experiment.Deploy(Choice.Quadratic, seed, root, train, calibration, task, Probe.ShortCost);
        var fresh = root.Fork(quadraticE: true);
        fresh.Train(train, task.AsSpan(0, 615 * Experiment.BatchSize), Experiment.BatchSize, Experiment.Rate);
        Check(BitsEqual(deployed.Model.Weights, fresh.Weights), "Deployment starts anew with zero c, unmasked updates and the domain-6 prefix");
        Check(!BitsEqual(deployed.Model.Weights, joint.Weights) && !BitsEqual(deployed.Model.Weights, cOnly.Weights), "Probe snapshots are discarded");

        Network Replay(TrainMask mask)
        {
            var model = root.Fork(quadraticE: true);
            for (int offset = 0; offset < batches.Length; offset += Experiment.BatchSize)
                model.Train(train, batches.AsSpan(offset, Experiment.BatchSize), Experiment.BatchSize, Experiment.Rate, mask);
            return model;
        }
    }

    private static void BudgetAndFallback()
    {
        const int seed = 827;
        var train = new Sample[Experiment.TrainSize];
        var calibration = Enumerable.Repeat(new Sample(1, 0, 0), Experiment.CalibrationSize).ToArray();
        var batches = Experiment.Batches(seed, Experiment.TaskDomain, 661);
        var root = Network.Create(seed);
        var expanded = root.ExpandE(seed);
        Check(root.Graph.Leaves.Single(l => l.Id == "E") == new Leaf("E", 2, 1) && expanded.Graph.Leaves.Count == 9 &&
            expanded.Graph.Leaves.All(l => l.Id != "E") && expanded.Graph.Edges.All(e => e.From.Vertex != "E" && e.To.Vertex != "E") &&
            expanded.Graph.Edges.Contains(new(new("C", 0), new("E/A", 0))) &&
            expanded.Graph.Edges.Contains(new(new("D", 0), new("E/B", 0))) &&
            expanded.Graph.Edges.Contains(new(new("E/E", 0), new("T", 0))) && expanded.ExtractChildren().ParameterCount == 24 &&
            BitsEqual(root.Weights[..20], expanded.Weights[..20]), "Real five-point replacement, ordered ports, unchanged upstream");
        root.Weights.Clear();
        Check(Probe.ClosedFormCost == 1792 && Probe.ShortTrainingCost == 6800 && Probe.ShortScoringCost == 1568 && Probe.ShortCost == 8368,
            "Closed-form and matched short-probe charges");
        var quadratic = Experiment.Deploy(Choice.Quadratic, seed, root, train, calibration, batches, Probe.ShortCost);
        var success = Experiment.Deploy(Choice.Expand, seed, root, train, calibration, batches, Probe.ShortCost);
        Check(quadratic.Cost == new ArmCost(270000, 8368, 0, 25, 615, 425) && quadratic.Handoff is null && quadratic.Model.Weights[^1] == 0,
            "Short-probe quadratic cost and zero coefficient on zero-gradient data");
        Check(success.Cost == new ArmCost(270000, 8368, 59136, 44, 270, 748) && success is { Deployment: "expandedE", Handoff.Passed: true },
            "Short-probe passing expansion cost");

        root.Weights[0] = 1;
        root.Weights[12] = 1;
        root.Weights[20] = 10;
        var failure = Experiment.Deploy(Choice.Expand, seed, root, train, calibration, batches, Probe.ShortCost);
        Check(failure is { Deployment: "root", Handoff.Passed: false } && failure.Handoff.Cost == new HandoffCost(4608, 128, 52224, 2304),
            "Failure retains all handoff charges");
        Check(failure.Cost == new ArmCost(270000, 8368, 59136, 24, 496, 408) && BitsEqual(failure.Model.Weights, root.Weights),
            "Failed handoff returns to the original graph and pays both probe and handoff");
    }

    private static void OldAnchors()
    {
        // Numeric anchors from RidgeBlindAction/results/action.json; no runtime cross-project access.
        var old = Experiment.TrainSeed(827).Select(Experiment.Observe).ToArray();
        Anchor(old[0], 0.09945151675654926, 0.03178022980154065, 0.033334992297168096, 0.040855178289205284, 0.036580640445083176,
            0.030933147694286248, 0.035322343609404006);
        Anchor(old[1], 0.0031684087704622393, 0.03668460789902372, 0.036769259278181816, 0.04042191917138132, 0.036252444007093106,
            0.030181936266549907, 0.035098280662926806);
        Check(Near(old[0].Arms.Continue.TestMse, 0.04314173296807528), "Old continuation metric");
        var failure = Experiment.Observe(Experiment.TrainSeed(829).First());
        Check(failure.Arms.FixedExpand.Handoff is { Passed: false } handoff && Near(handoff.PortRmse[0], 0.26632428321400314) &&
            Near(failure.Arms.FixedExpand.TestMse, 0.04099439345315695) && failure.Arms.FixedExpand.Cost.TaskUpdates == 516 &&
            failure.Probes.ClosedForm.Selection == Choice.Quadratic && failure.Arms.PaidClosedForm.Cost.TaskUpdates == 631 &&
            Near(failure.Arms.PaidClosedForm.TestMse, 0.044305300215676705), "Old calibration failure and paid quadratic anchors");

        static void Anchor(SeedResult row, double bFit, double b, double f, double quadratic, double expand, double rmse, double paid)
        {
            var signal = row.Probes.ClosedForm;
            Check(signal.ClosedFormCoefficient is double coefficient && Near(coefficient, bFit) && Near(signal.B, b) && Near(signal.F, f) &&
                signal.Selection == Choice.Expand, "Old closed-form probe and decision anchor");
            Check(row.Arms.FixedExpand.Handoff is { Passed: true } handoff && Near(handoff.PortRmse[0], rmse) &&
                Near(row.Arms.FixedQuadratic.TestMse, quadratic) && Near(row.Arms.FixedExpand.TestMse, expand) &&
                Near(row.Arms.PaidClosedForm.TestMse, paid), "Old handoff and final test anchors");
        }
    }

    private static void ReportInvariants()
    {
        var reports = Experiment.Run();
        Check(reports.Select(r => r.WarmupUpdates).SequenceEqual([64, 256]), "Two prespecified checkpoints");
        foreach (var report in reports)
        {
            Check(report.Seeds.Select(s => s.Seed).SequenceEqual(Experiment.Seeds), "Exactly the prespecified seed cohort");
            foreach (var row in report.Seeds)
            {
                var a = row.Arms;
                Check(a.FixedQuadratic.Cost.TaskUpdates == 635 && a.Continue.Cost.TaskUpdates == 661 &&
                    a.FixedExpand.Cost.TaskUpdates == (a.FixedExpand.Handoff is { Passed: true } ? 281 : 516), "Fixed arms retain their old budget branches");
                Check(row.T == a.FixedExpand.TestMse - a.FixedQuadratic.TestMse && row.V == a.FixedExpand.ValidationMse - a.FixedQuadratic.ValidationMse,
                    "Paying probe arms are not used for T or V");
                Check(a.PaidClosedForm.Cost.ProbeCost == 1792 && a.PaidCOnly.Cost.ProbeCost == 8368 && a.PaidJoint.Cost.ProbeCost == 8368,
                    "Per-seed probe charges match the protocol");
                foreach (var arm in new[] { a.FixedQuadratic, a.FixedExpand, a.Continue, a.PaidClosedForm, a.PaidCOnly, a.PaidJoint })
                    Check(arm.Cost.Remainder >= 0 && arm.Cost.Remainder < arm.Cost.UnitCost, "Maximal whole number of updates within budget");
            }
        }

        var rows = (SeedResult[])reports[0].Seeds.Clone();
        var excluded = rows[0];
        rows[0] = excluded with { Probes = excluded.Probes with { Joint = new(Signal.Epsilon, 0) } };
        var summary = CheckpointReport.Create(64, rows);
        Check(summary.Seeds.Length == rows.Length && summary.Ranking.Joint.RankedSeeds == rows.Length - 1 &&
            summary.Ranking.Joint.ExcludedSeeds.SequenceEqual([excluded.Seed]), "Baseline-floor row is retained but excluded only from the affected ranking");
    }

    private static bool Near(double x, double y) => Math.Abs(x - y) <= 1e-10;

    private static bool BitsEqual(ReadOnlySpan<double> a, ReadOnlySpan<double> b)
    {
        if (a.Length != b.Length) return false;
        for (int i = 0; i < a.Length; i++)
            if (BitConverter.DoubleToInt64Bits(a[i]) != BitConverter.DoubleToInt64Bits(b[i])) return false;
        return true;
    }

    private static void Check(bool condition, string name)
    {
        if (!condition) throw new InvalidOperationException(name);
    }
}
