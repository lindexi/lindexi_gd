using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MathGraph.LayerPlanner.Tests;

[TestClass]
public sealed class ExhaustiveChoiceTests
{
    [TestMethod]
    [DataRow(0)]
    [DataRow(1)]
    [DataRow(2)]
    public void ChoicesAndRangesMatchAnIndependentSmallGraphEnumeration(int degreeSet)
    {
        LayerDegree[] degrees = degreeSet switch
        {
            0 => [new(1, 1), new(2, 1)],
            1 => [new(1, 1), new(2, 1), new(1, 2)],
            _ => [new(1, 2), new(2, 1), new(2, 2)]
        };
        for (int p = 1; p <= 3; p++)
        for (int q = 1; q <= 3; q++)
        for (int layers = 1; layers <= 3; layers++)
        {
            var options = new LayerPlannerOptions(p, q, layers, degreeSet == 0 ? null : degrees);
            var session = new LayerPlannerSession(options);
            var widths = Enumerable.Range(0, layers).Select(_ => new HashSet<int>()).ToArray();
            string context = $"P={p}, Q={q}, L={layers}, degreeSet={degreeSet}";
            VerifyPrefixes(Enumerable.Repeat(1, p).ToArray(), 0);

            Assert.AreEqual(widths[0].Count > 0, LayerPlanner.TryCreatePlan(options) is not null, context);
            for (int layer = 0; layer < layers; layer++)
            {
                var actual = LayerPlanner.GetFeasibleWidths(options, layer + 1)
                    .SelectMany(range => Enumerable.Range(range.Min, range.Max - range.Min + 1));
                CollectionAssert.AreEqual(widths[layer].Order().ToArray(), actual.ToArray(), $"{context}, layer={layer + 1}");
            }

            void VerifyPrefixes(int[] previous, int depth)
            {
                var actual = session.GetChoices().ToArray();
                if (depth == layers)
                {
                    Assert.AreEqual(0, actual.Length, context);
                    return;
                }

                var expected = Enumerate(previous, degrees).Select(shape =>
                    (Key: Key(shape.Counts, shape.Outputs.Length, shape.Outputs.Sum()),
                     Feasible: CanFinish(shape.Outputs, degrees, q, layers - depth - 1), shape.Outputs)).ToArray();
                CollectionAssert.AreEquivalent(expected.Select(x => (x.Key, x.Feasible)).ToArray(),
                    actual.Select(x => (Key(x.DegreeCounts, x.Width, x.OutgoingEdges), x.IsGloballyFeasible)).ToArray(),
                    $"{context}, depth={depth}, previous=[{string.Join(",", previous)}]");
                CollectionAssert.AreEqual(actual.Select(x => x.Width).Order().ToArray(), actual.Select(x => x.Width).ToArray(), context);

                foreach (var choice in actual.Where(choice => choice.IsGloballyFeasible))
                {
                    string key = Key(choice.DegreeCounts, choice.Width, choice.OutgoingEdges);
                    var next = expected.Single(x => x.Key == key);
                    var committed = session.SelectChoice(choice);
                    Assert.AreEqual(key, Key(committed.DegreeCounts, committed.Width, committed.OutgoingEdges), context);
                    widths[depth].Add(next.Outputs.Length);
                    VerifyPrefixes(next.Outputs, depth + 1);
                    session.ResetToLayer(depth);
                }
            }
        }
    }

    private static string Key(IEnumerable<LayerDegreeCount> counts, int width, long edges)
        => $"{width}/{edges}:" + string.Join(",", counts.OrderBy(x => x.Degree.InputDegree).ThenBy(x => x.Degree.OutputDegree)
            .Select(x => $"({x.Degree.InputDegree},{x.Degree.OutputDegree})={x.Count}"));

    private static bool CanFinish(int[] outgoing, LayerDegree[] degrees, int q, int remaining)
    {
        if (remaining == 0)
            return CanPlaceRow(outgoing, Enumerable.Repeat(1, q).ToArray(), 0);

        return Enumerate(outgoing, degrees).Any(shape => CanFinish(shape.Outputs, degrees, q, remaining - 1));
    }

    private static IEnumerable<(LayerDegreeCount[] Counts, int[] Outputs)> Enumerate(int[] previous, LayerDegree[] degrees)
    {
        var counts = new int[degrees.Length];
        return EnumerateCounts(0, previous.Sum());

        IEnumerable<(LayerDegreeCount[] Counts, int[] Outputs)> EnumerateCounts(int index, int incoming)
        {
            if (index == degrees.Length)
            {
                if (incoming != 0)
                    yield break;

                var terms = degrees.Select((degree, i) => new LayerDegreeCount(degree, counts[i])).Where(x => x.Count > 0).ToArray();
                var inputs = terms.SelectMany(x => Enumerable.Repeat(x.Degree.InputDegree, x.Count)).ToArray();
                if (CanPlaceRow(previous, inputs, 0))
                    yield return (terms, terms.SelectMany(x => Enumerable.Repeat(x.Degree.OutputDegree, x.Count)).ToArray());
                yield break;
            }

            int inputDegree = degrees[index].InputDegree;
            for (int count = 0; count <= incoming / inputDegree; count++)
            {
                counts[index] = count;
                foreach (var shape in EnumerateCounts(index + 1, incoming - count * inputDegree))
                    yield return shape;
            }
        }
    }

    // Try actual edges of a 0/1 adjacency matrix instead of using the planner's degree-profile criterion.
    private static bool CanPlaceRow(int[] left, int[] right, int row)
        => row == left.Length ? right.All(x => x == 0) : PickTargets(left, right, row, left[row], 0);

    private static bool PickTargets(int[] left, int[] right, int row, int needed, int start)
    {
        if (needed == 0)
            return CanPlaceRow(left, right, row + 1);

        var tried = new HashSet<int>();
        for (int i = start; i <= right.Length - needed; i++)
        {
            if (right[i] == 0 || !tried.Add(right[i]))
                continue;
            right[i]--;
            bool success = PickTargets(left, right, row, needed - 1, i + 1);
            right[i]++;
            if (success)
                return true;
        }
        return false;
    }
}
