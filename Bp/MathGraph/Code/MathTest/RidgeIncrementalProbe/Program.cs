using System.Resources;
using System.Text.Json;
using System.Text.Json.Serialization;
using MathGraph.RidgeIncrementalProbe;

var resources = new ResourceManager("RidgeIncrementalProbe.CliStrings", typeof(Experiment).Assembly);
try
{
    switch (args)
    {
        case ["--self-test"]:
            SelfTests.Run();
            Console.WriteLine(Text("SelfTestPassed"));
            return 0;
        case ["--export", var directory]:
            Export(directory);
            return 0;
        default:
            Console.Error.WriteLine(Text("Usage"));
            return 2;
    }
}
catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or JsonException)
{
    Console.Error.WriteLine(Text("Error"), ex.Message);
    return 1;
}

void Export(string directory)
{
    ArgumentException.ThrowIfNullOrWhiteSpace(directory);
    string destination = Path.Combine(Path.GetFullPath(directory, AppContext.BaseDirectory), "increment.json");
    var report = new
    {
        schema = "ridge-incremental-probe/v1",
        configuration = new
        {
            task = "ridge",
            fixedPoint = Experiment.FixedPoint,
            operatorFamily = "z + a*tanh(z); quadratic adds c*u*v at original E only",
            seeds = Experiment.Seeds,
            warmupUpdates = Experiment.Checkpoints,
            batchSize = Experiment.BatchSize,
            learningRate = Experiment.Rate,
            gradientClip = Experiment.Clip,
            portRmseThreshold = Experiment.PortThreshold,
            localUpdates = Experiment.LocalUpdates,
            budgetPerArm = Experiment.Budget,
            rootInitializationDomain = Experiment.RootInitializationDomain,
            replacementInitializationDomain = Experiment.ReplacementInitializationDomain,
            warmupBatchDomain = Experiment.WarmupDomain,
            taskBatchDomain = Experiment.TaskDomain,
            localBatchDomain = Experiment.LocalDomain,
            parameters = new { root = Experiment.RootParameters, quadratic = Experiment.QuadraticParameters, expanded = Experiment.ExpandedParameters },
            train = new { domain = Experiment.TrainDomain, samples = Experiment.TrainSize },
            calibration = new { domain = Experiment.CalibrationDomain, samples = Experiment.CalibrationSize },
            decision = new { domain = Experiment.DecisionDomain, samples = Probe.SampleCount },
            validation = new { domain = Experiment.ValidationDomain, samples = Experiment.ValidationSize },
            test = new { domain = Experiment.TestDomain, samples = Experiment.TestSize },
            shortProbes = new
            {
                updates = Probe.ShortUpdates,
                batchDomain = Probe.BatchDomain,
                trainingCostPerCopy = Probe.TrainingCost,
                singleTotalCost = Probe.SingleCost,
                incrementalCost = Probe.PairedCost,
                equalCostTotalCost = Probe.PairedCost,
                upstreamOnly = "A/B/C/D train; original E and c are frozen",
                joint = "A/B/C/D and c train; original E is frozen",
                sampling = "Both copies start at c=0 and compute the full 25-parameter gradient on identical ordered indices, then mask and clip."
            },
            epsilon = Signals.Epsilon,
            threshold = Signals.Threshold,
            totalMseRatio = Signals.TotalMseRatio
        },
        definitions = new
        {
            b = "Original checkpoint MSE on the 32 decision samples.",
            u = "Upstream-only endpoint MSE on the same decision samples.",
            j = "Joint endpoint MSE on the same decision samples.",
            s = "(B-J)/B for the single-total and equal-cost-total rules.",
            a = "(B-U)/B, the upstream component.",
            i = "(U-J)/B for the incremental rule; S=A+I up to rounding.",
            selection = "Scores are null when B <= epsilon and the rule attempts expansion. Otherwise quadratic iff J < 0.95*B (total) or U-J > 0.05*B (incremental); all other cases attempt expansion.",
            t = "Fixed expansion test MSE minus fixed quadratic test MSE; paid fallbacks remain included.",
            v = "Same fixed-action difference on validation.",
            spearman = "Pearson correlation of average ranks within checkpoint. Rows with B <= epsilon are excluded; null for a constant axis or fewer than two eligible rows. Primary contrast: rho(I,T) - rho(S,T).",
            paired = "Incremental minus comparison arm MSE within the same seed and checkpoint; negative is a win, exact zero is a tie.",
            costs = "Per-arm proxy charges, not elapsed time or FLOPs. The report computes shared diagnostics once but charges each policy for its required probes. Probe and handoff charges are deducted before taking the floor of affordable task updates; warmup and final holdouts are not charged.",
            deployment = "Fresh original checkpoint and common domain-6 batch prefix for all arms. New c starts at zero. Probe weights and batches are not carried into deployment.",
            interpretation = "The increment measures allowing c to train under this short-training protocol, including feedback through the upstream trajectory. It is not a general causal claim."
        },
        checkpoints = Experiment.Run()
    };

    var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    options.Converters.Add(new JsonStringEnumConverter<Choice>(JsonNamingPolicy.CamelCase));
    options.Converters.Add(new JsonStringEnumConverter<Deployment>(JsonNamingPolicy.CamelCase));
    string json = JsonSerializer.Serialize(report, options);
    Directory.CreateDirectory(Path.GetDirectoryName(destination) ?? throw new InvalidOperationException());
    File.WriteAllText(destination, json + "\n");
    Console.WriteLine(Text("Output"), destination);
}

string Text(string key) => resources.GetString(key) ?? throw new MissingManifestResourceException(key);
