using System.Resources;
using System.Text.Json;
using System.Text.Json.Serialization;
using MathGraph.RidgeUpstreamProbe;

var resources = new ResourceManager("RidgeUpstreamProbe.CliStrings", typeof(Experiment).Assembly);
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
    string destination = Path.Combine(Path.GetFullPath(directory, AppContext.BaseDirectory), "probe.json");
    var checkpoints = Experiment.Run();
    var report = new
    {
        schema = "ridge-upstream-probe/v1",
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
            train = new { domain = Experiment.TrainDomain, samples = Experiment.TrainSize },
            calibration = new { domain = Experiment.CalibrationDomain, samples = Experiment.CalibrationSize },
            decision = new { domain = Experiment.DecisionDomain, samples = Probe.SampleCount },
            validation = new { domain = Experiment.ValidationDomain, samples = Experiment.ValidationSize },
            test = new { domain = Experiment.TestDomain, samples = Experiment.TestSize },
            closedForm = new { fitSamples = Probe.SampleCount, overheadPerSample = Probe.ClosedFormOverheadPerSample, cost = Probe.ClosedFormCost },
            shortProbes = new
            {
                updates = Probe.ShortUpdates,
                batchDomain = Probe.ShortBatchDomain,
                gradientParameters = Experiment.QuadraticParameters,
                trainingCost = Probe.ShortTrainingCost,
                scoringCost = Probe.ShortScoringCost,
                costEach = Probe.ShortCost,
                cOnly = "c",
                joint = "All A/B/C/D parameters and c; original E W,b,a frozen in both",
                sampling = "Identical ordered indices in both probes, sampled with replacement from all 96 training samples."
            },
            epsilon = Signal.Epsilon,
            mseRatio = Signal.MseRatio
        },
        definitions = new
        {
            b = "Original checkpoint root MSE on the 32 decision samples.",
            f = "Corrected root MSE on the same samples, using the closed-form correction or the short-trained copy.",
            s = "(B-F)/B; null when B <= epsilon. Such rows are retained but not ranked.",
            selection = "Quadratic iff B > epsilon and F < mseRatio * B; otherwise try expansion.",
            t = "Fixed expansion test MSE minus fixed quadratic test MSE; failed expansions remain included.",
            v = "Fixed expansion validation MSE minus fixed quadratic validation MSE.",
            spearman = "Pearson correlation of average ranks by checkpoint; null for a constant axis or fewer than two eligible rows.",
            paired = "Paid joint minus comparison arm MSE within seed and checkpoint; negative is a win, exact zero is a tie.",
            costs = "Proxy units, not elapsed time or FLOPs. Probe and handoff charges are nonrefundable; warmup and final holdouts excluded.",
            deployment = "Each arm starts from the original checkpoint and domain-6 batch prefix; new c starts at zero. No probe weights or batches are reused.",
            interpretation = "Joint short training may learn the task upstream; the score does not isolate the causal effect of adding c*u*v."
        },
        checkpoints
    };

    var options = new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true };
    options.Converters.Add(new JsonStringEnumConverter<Choice>(JsonNamingPolicy.CamelCase));
    string json = JsonSerializer.Serialize(report, options);
    Directory.CreateDirectory(Path.GetDirectoryName(destination) ?? throw new InvalidOperationException());
    File.WriteAllText(destination, json + "\n");
    Console.WriteLine(Text("Output"), destination);
}

string Text(string key) => resources.GetString(key) ?? throw new MissingManifestResourceException(key);
