using System.Globalization;

namespace MathGraph.OperatorVsExpansion;

/// <summary>Formats the frozen experiment results without repeating training or making decisions.</summary>
public static class StudyReport
{
    /// <summary>Writes mean test MSE, paired differences and validation winner counts.</summary>
    public static void Write(Study study, TextWriter output)
    {
        ArgumentNullException.ThrowIfNull(study);
        ArgumentNullException.ThrowIfNull(output);
        var groups = study.Trials.GroupBy(t => (t.Task, t.Direction)).ToArray();
        output.WriteLine(Invariant($"{study.Trials.Count} paired trials; fixed updates={study.FixedUpdates}; factorial proxy budget={study.FactorialBudget}; search proxy budget={study.SearchBudget}"));
        output.WriteLine("task/direction protocol | test MSE (root-base root-operator expanded-base expanded-operator) | paired contrast: oper@root expand@base oper@expanded interaction | initial expansion drift");
        foreach (var group in groups)
        foreach (string protocol in new[] { "updates", "budget" })
        {
            var rows = Rows(group, protocol);
            double[] contrasts = [rows.Average(r => r[1].TestMse - r[0].TestMse), rows.Average(r => r[2].TestMse - r[0].TestMse),
                rows.Average(r => r[3].TestMse - r[2].TestMse), rows.Average(r => (r[3].TestMse - r[2].TestMse) - (r[1].TestMse - r[0].TestMse))];
            output.WriteLine(Invariant($"{group.Key.Task}/{group.Key.Direction} {protocol} | {Numbers(Means(rows))} | {Numbers(contrasts)} | {rows.Average(r => r[2].InitialDriftRmse):F6}"));
        }

        output.WriteLine("task/direction | test MSE (base random score random@score-updates) | score wins vs random (budget updates) | same point | score updates | selection proxy");
        foreach (var group in groups)
        {
            var rows = Rows(group, "search");
            output.WriteLine(Invariant($"{group.Key.Task}/{group.Key.Direction} | {Numbers(Means(rows))} | {rows.Count(r => r[2].TestMse < r[1].TestMse)} {rows.Count(r => r[2].TestMse < r[3].TestMse)} | {group.Count(t => t.ScoredPoint == t.RandomPoint)} | {rows[0][2].Updates} | {rows[0][2].SelectionCost}"));
        }

        output.WriteLine("Validation winners (test MSE reported only after selection):");
        foreach (var (name, counts) in new[]
        {
            ("updates", study.Trials.GroupBy(t => t.FixedUpdateValidationWinner)),
            ("budget", study.Trials.GroupBy(t => t.FactorialBudgetValidationWinner)),
            ("search", study.Trials.GroupBy(t => t.SearchValidationWinner))
        })
        {
            double selectedMse = counts.SelectMany(g => g.Select(t => t.Results.Single(r => r.Arm == g.Key).TestMse)).Average();
            output.WriteLine(Invariant($"{name}: {string.Join(", ", counts.OrderBy(c => c.Key, StringComparer.Ordinal).Select(c => $"{c.Key}={c.Count()}"))}; selected test MSE={selectedMse:F6}"));
        }
    }

    private static Result[][] Rows(IEnumerable<Trial> trials, string protocol) => trials.Select(t =>
        t.Results.Where(r => r.Arm.StartsWith(protocol + "/", StringComparison.Ordinal)).ToArray()).ToArray();

    private static IEnumerable<double> Means(Result[][] rows) => Enumerable.Range(0, rows[0].Length).Select(i => rows.Average(r => r[i].TestMse));
    private static string Numbers(IEnumerable<double> values) => string.Join(" ", values.Select(x => x.ToString("F6", CultureInfo.InvariantCulture)));
    private static string Invariant(FormattableString message) => message.ToString(CultureInfo.InvariantCulture);
}
