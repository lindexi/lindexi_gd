namespace MathGraph.ActionDuelReplay;

internal static class ReplayDataChecks
{
    internal static void Verify(IReadOnlyList<ReplayRow> rows)
    {
        if (rows.Count != 64) throw new InvalidOperationException("Expected 64 archived decisions.");
        Check("ridge", 64, 6, 5, 0.03752684096349931);
        Check("ridge", 256, 4, 11, 0.035602);
        Check("interaction", 64, 7, 0, 0.12253358399309955);
        Check("interaction", 256, 9, 2, 0.09970828643959882);

        foreach (var row in rows)
        {
            if (row.HandoffCost != 59136 || row.Budget != 270000 || row.Operator.Updates != 635 || row.Continue.Updates != 661 ||
                row.Expansion.Updates != (row.Passed ? 281 : 516) || row.PilotTrainingCost != (row.Passed ? 106811 : 0) ||
                row.EvaluationCost != (row.Passed ? 2208 : 0) || row.Duel.Updates != (!row.Passed ? 496 : row.Expanded ? 168 : 434))
                throw new InvalidOperationException($"Unexpected budget profile for {row.Task}/{row.Checkpoint}/{row.Seed}.");
        }

        void Check(string task, int checkpoint, int forced, int expansions, double mean)
        {
            var group = rows.Where(row => row.Task == task && row.Checkpoint == checkpoint).ToArray();
            if (group.Length != 16 || group.Count(row => !row.Passed) != forced || group.Count(row => row.Expanded) != expansions ||
                Math.Abs(group.Average(row => row.Duel.TestMse) - mean) > 0.0000005)
                throw new InvalidOperationException($"Unexpected archive summary for {task}/{checkpoint}.");
        }
    }
}
