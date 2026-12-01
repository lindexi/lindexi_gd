using System.Text.Json;
using MathGraph.ForwardSingleProposal;

if (args is ["--self-test"])
{
    SelfTests.Run();
    Console.WriteLine("Self-test passed: legacy ridge values, ordered topology, failure costs, random domain, matching, same-point parity, holdout isolation, and replay.");
    return 0;
}

if (args is not ["--export", var output] || string.IsNullOrWhiteSpace(output))
{
    Console.Error.WriteLine("Usage: ForwardSingleProposal --self-test | --export <directory> (relative to the executable)");
    return 2;
}

var report = ProposalReport.Create(Experiment.Run());
string directory = Path.GetFullPath(output, AppContext.BaseDirectory);
Directory.CreateDirectory(directory);
string path = Path.Combine(directory, "proposal.json");
using (var file = File.Create(path))
    JsonSerializer.Serialize(file, report, ProposalJsonContext.Default.ProposalReport);

Console.WriteLine($"Exported {report.Pairs.Length} pairs to {path}.");
Print("Fixed E vs. single random", report.Summary.FixedEVsRandom);
Print("Fixed E vs. its matched continue", report.Summary.FixedEVsMatchedContinue);
Print("Fixed E vs. full-budget continue", report.Summary.FixedEVsFullBudgetContinue);
Print("Random vs. its matched continue", report.Summary.RandomVsMatchedContinue);
Print("Random vs. full-budget continue", report.Summary.RandomVsFullBudgetContinue);
Console.WriteLine($"Passed: fixed E {report.Summary.FixedEHandoff.Passed}/{report.Pairs.Length}, random {report.Summary.RandomHandoff.Passed}/{report.Pairs.Length}; same point: {report.Summary.SamePointCount}.");
Console.WriteLine(string.Join(", ", report.Summary.Positions.Select(row => $"{row.Point}: fixed {row.FixedE.Passed}/{row.FixedE.Attempts}, random {row.Random.Passed}/{row.Random.Attempts}")));
return 0;

static void Print(string name, Comparison comparison) => Console.WriteLine(FormattableString.Invariant(
    $"{name}: means {comparison.MeanCandidate:G10} vs. {comparison.MeanReference:G10}; paired difference mean {comparison.MeanDifference:G10}, median {comparison.MedianDifference:G10}; W/T/L {comparison.Wins}/{comparison.Ties}/{comparison.Losses}."));
