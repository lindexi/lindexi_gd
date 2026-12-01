using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using MathGraph.RidgeDuelGap;

try
{
    if (args is ["--self-test"])
    {
        SelfTests.Run();
        return 0;
    }

    var (input, outputDirectory) = args switch
    {
        ["--analyze", var archive, var directory] => (Path.GetFullPath(archive), Path.GetFullPath(directory)),
        ["--analyze"] => (Path.Combine(AppContext.BaseDirectory, "duel.json"), AppContext.BaseDirectory),
        _ => throw new ArgumentException("Usage: RidgeDuelGap --self-test | --analyze [<archive path> <output directory>]")
    };
    string output = Path.Combine(outputDirectory, "gap.json");
    Archive.Require(!string.Equals(input, output, OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal),
        "The output must not overwrite the input.");
    byte[] bytes = File.ReadAllBytes(input);
    using var document = JsonDocument.Parse(bytes);
    var checkpoints = Archive.Read(document.RootElement);
    var report = new
    {
        schemaVersion = 1,
        task = "ridge",
        fixedPoint = "E",
        input = new
        {
            fileName = Path.GetFileName(input),
            expectedArchive = "Bp/MathGraph/Code/MathTest/RidgeActionDuel/results/duel.json",
            sha256 = Convert.ToHexStringLower(SHA256.HashData(bytes))
        },
        fieldDefinitions = new
        {
            q = "MSE of the fixed operator strategy (local product at E).",
            x = "MSE of the fixed attempt-expansion strategy: expand at E on a passed handoff; otherwise deploy root with the remaining full-arm budget, charging the failed handoff.",
            d = "MSE of the archived duel deployment.",
            p = "MSE of the selected fixed strategy: X only for ExpansionWon; otherwise Q, including OperatorWonTie and forced operator.",
            o = "min(Q,X), descriptive per-seed hindsight comparator only; not a deployable policy and never used to select a new strategy. Continue is excluded.",
            k = "D - P: same-selected-action contrast at different training budgets; can be negative and is not a pure causal cost estimate.",
            r = "P - O: nonnegative selected/forced action gap; forced rows are excluded from pilot comparison counts.",
            g = "D - O = K + R.",
            means = "Equal seed weights within each checkpoint and group. Contribution is group sum / 16. Empty groups have null mean/median and zero contribution. Medians are not additive.",
            fixedActionTies = "Exact equality of Q and X on the reported split; separate from pilot decision ties.",
            pilot = "Null when no pilot ran; otherwise the two archived decision MSEs on 32 samples and both candidates' charged costs.",
            deployment = "DeployedTaskUpdates counts post-checkpoint updates on the deployed trajectory, including winner pilot updates when run, never losing pilot or local fit. ChargedTaskUpdates includes both pilots when run. ActualCost is the full arm charge, excluding final diagnostic validation and test; units are a parameter-count proxy, not wall clock or FLOPs.",
            scope = "Test and diagnostic validation are separate descriptive analyses; the checkpoints share seeds and are not pooled. No training, threshold tuning, or test-based policy selection."
        },
        checkpoints
    };
    Directory.CreateDirectory(outputDirectory);
    using (var stream = File.Create(output))
        JsonSerializer.Serialize(stream, report, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true });
    Console.WriteLine($"Analyzed {checkpoints.Length} checkpoints x {Archive.SeedCount} seeds; SHA-256 {report.input.sha256}");
    foreach (var checkpoint in checkpoints)
    {
        Print(checkpoint.WarmupUpdates, "test", checkpoint.Test);
        Print(checkpoint.WarmupUpdates, "diagnosticValidation", checkpoint.DiagnosticValidation);
    }
    Console.WriteLine($"Wrote {output}");
    return 0;
}
catch (Exception ex) when (ex is ArgumentException or IOException or UnauthorizedAccessException or JsonException
    or InvalidDataException or InvalidOperationException or FormatException or KeyNotFoundException)
{
    Console.Error.WriteLine(ex.Message);
    return 1;
}

static void Print(int warmup, string split, Partition partition)
{
    foreach (var group in partition.Groups.Prepend(partition.All))
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"{warmup} {split} {group.Group} n={group.N}: mean K/R/G={group.K.Mean:G8}/{group.R.Mean:G8}/{group.G.Mean:G8}"));
    Console.WriteLine($"{warmup} {split} pilots lower/higher/tied={partition.PilotComparison.SelectedLower}/{partition.PilotComparison.SelectedHigher}/{partition.PilotComparison.FixedActionTies}");
}
