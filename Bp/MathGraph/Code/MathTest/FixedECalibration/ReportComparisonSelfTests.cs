using System.Text.Json;
using System.Text.Json.Nodes;

namespace MathGraph.FixedECalibration;

internal static class ReportComparisonSelfTests
{
    internal static void Run()
    {
        var rows = Experiment.Seeds.Select(CreateRow).ToArray();
        var actions = CreateActions(rows);
        string calibration = CreateCalibration(rows);
        RequireCount(actions, calibration);
        RequireCount(actions, CreateCalibration(rows.Reverse().ToArray()));

        int seed = rows[0].Seed;
        string a = $"actions.seeds[seed={seed}]";
        string c = $"calibration.seeds[seed={seed}]";
        Reject(actions, ChangeCalibration(row => row["domain4"]!["passed"] = !rows[0].Domain4.Passed),
            $"{a}.passed != {c}.domain4.passed");
        Reject(actions, ChangeCalibration(row => row["domain4"]!["portRmse"]![0] = Math.BitIncrement(rows[0].Domain4.PortRmse[0])),
            $"{a}.calibrationRmse[0] != {c}.domain4.portRmse[0]");
        Reject(actions, ChangeCalibration(row => row["domain4"]!["portRmse"] = new JsonArray()),
            $"{c}.domain4.portRmse: expected 1 output port");
        Reject(actions, ChangeCalibration(row => row["continueRoot"]!["validationMse"] = "0.1"),
            $"{c}.continueRoot.validationMse: expected a finite number");
        Reject(actions, ChangeCalibration(row => row["changeFamily"]!["testMse"] = JsonNode.Parse("1e999")),
            $"{c}.changeFamily.testMse: expected a finite number");
        Reject(actions, ChangeCalibration(row => row["changeFamily"]!["cost"]!.AsObject().Remove("actualCost")),
            $"{c}.changeFamily.cost.actualCost: missing field");
        Reject(actions, ChangeCalibration(row => row["domain4"]!["outcome"]!["cost"]!["taskUpdates"] = 281.5),
            $"{c}.domain4.outcome.cost.taskUpdates: expected a 32-bit integer");
        Reject(actions, ChangeCalibration(row => row["handoffPerView"]!["total"] = rows[0].HandoffPerView.Total + 1),
            $"{a}.handoff.total != {c}.handoffPerView.total");
        Reject(actions, ChangeCalibration(row => row["seed"] = 1), $"calibration.seeds[seed=1].seed: unexpected seed");
        Reject(actions, ChangeCalibration(row => row["seed"] = rows[1].Seed), $"calibration.seeds[seed={rows[1].Seed}].seed: duplicate seed");
        Reject(CreateActions(rows[1..]), calibration, $"{a}.seed: missing seed");
        Reject(CreateActions([.. rows, rows[0]]), calibration, $"{a}.seed: duplicate seed");
        Reject(actions, CreateCalibration(rows[1..]), $"{c}.seed: missing seed");
        Reject(actions, calibration.Replace("\"passed\": true", "\"passed\": true, \"passed\": true", StringComparison.Ordinal),
            $"{c}.domain4.passed: duplicate field");

        string ChangeCalibration(Action<JsonObject> change)
        {
            var document = JsonNode.Parse(calibration)!.AsObject();
            change(document["seeds"]![0]!.AsObject());
            return document.ToJsonString();
        }
    }

    private static SeedResult CreateRow(int seed)
    {
        double sample = seed / 1024.0;
        double rmse = sample / 4;
        var continued = new Outcome(new(270_000, 24, 661, 408, 269_688, 0), sample, sample + 0.03125);
        var changed = new Outcome(new(270_000, 25, 635, 425, 269_875, 0), sample + 0.125, sample + 0.15625);
        var expanded = new Outcome(new(270_000, 44, 281, 748, 210_188, 59_136), sample + 0.25, sample + 0.28125);
        var fallback = new Outcome(new(270_000, 24, 516, 408, 210_528, 59_136), sample + 0.5, sample + 0.53125);
        return new(seed, new(4, [rmse], true, "expanded", expanded), new(31, [0.125], false, "rootFallback", fallback),
            new(4_608, 128, 52_224, 2_304), changed, continued, null);
    }

    private static string CreateActions(SeedResult[] rows) => JsonSerializer.Serialize(new
    {
        seeds = rows.Select(row => new
        {
            seed = row.Seed,
            calibrationRmse = row.Domain4.PortRmse,
            passed = row.Domain4.Passed,
            handoff = row.HandoffPerView,
            @continue = row.ContinueRoot,
            quadratic = row.ChangeFamily,
            expand = row.Domain4.Outcome
        })
    }, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });

    private static string CreateCalibration(SeedResult[] rows) =>
        JsonSerializer.Serialize(CalibrationReport.Create(rows), CalibrationJsonContext.Default.CalibrationReport);

    private static int Compare(string actions, string calibration)
    {
        using var left = JsonDocument.Parse(actions);
        using var right = JsonDocument.Parse(calibration);
        return ReportComparison.Compare(left.RootElement, right.RootElement);
    }

    private static void RequireCount(string actions, string calibration)
    {
        if (Compare(actions, calibration) != Experiment.Seeds.Count)
            throw new InvalidOperationException("All synthetic seeds must match.");
    }

    private static void Reject(string actions, string calibration, string expectedDiagnostic)
    {
        try
        {
            Compare(actions, calibration);
        }
        catch (InvalidDataException error) when (error.Message.Contains(expectedDiagnostic, StringComparison.Ordinal))
        {
            return;
        }
        throw new InvalidOperationException($"Expected comparison failure: {expectedDiagnostic}.");
    }
}
