using MathGraph.StructureSelection;

namespace MathGraph.OperatorVsExpansion;

internal readonly record struct Sample(double X0, double X1, double Y);
internal sealed record Linearization(double[] Residual, double[,] Existing, IReadOnlyDictionary<string, double[,]> Added);

internal sealed class Network
{
    private sealed record Node(Leaf Leaf, int[] Inputs, int[] Outputs, int Offset)
    {
        internal int ParameterCount => Outputs.Length * (Inputs.Length + 2);
    }

    private readonly Node[] nodes;
    private readonly Node? quadratic;
    private readonly int target;
    private readonly int baseCount;
    private readonly double[] values;
    private readonly double[] nonlinear;
    private readonly double[] adjoints;

    private Network(FivePointGraph graph, string? quadraticPoint)
    {
        Graph = graph;
        var available = new Dictionary<Port, int> { [new("S0", 0)] = 0, [new("S1", 0)] = 1 };
        var sources = graph.Edges.ToDictionary(e => e.To, e => e.From);
        var pending = graph.Leaves.ToList();
        var sorted = new List<Node>();
        int slots = 2;
        while (pending.Count > 0)
        {
            int ready = pending.FindIndex(l => Enumerable.Range(0, l.Inputs)
                .All(i => available.ContainsKey(sources[new(l.Id, i)])));
            if (ready < 0) throw new InvalidOperationException("The graph is not acyclic.");
            var leaf = pending[ready];
            pending.RemoveAt(ready);
            var inputs = Enumerable.Range(0, leaf.Inputs).Select(i => available[sources[new(leaf.Id, i)]]).ToArray();
            var outputs = new int[leaf.Outputs];
            for (int o = 0; o < outputs.Length; o++) available.Add(new(leaf.Id, o), outputs[o] = slots++);
            var node = new Node(leaf, inputs, outputs, baseCount);
            sorted.Add(node);
            baseCount += node.ParameterCount;
        }

        nodes = sorted.ToArray();
        target = available[sources[new("T", 0)]];
        quadratic = quadraticPoint is null ? null : nodes.Single(n => n.Leaf.Id == quadraticPoint);
        Weights = new double[baseCount + (quadratic?.Outputs.Length ?? 0)];
        values = new double[slots];
        nonlinear = new double[slots];
        adjoints = new double[slots];
    }

    internal FivePointGraph Graph { get; }
    internal double[] Weights { get; }
    internal int ParameterCount => Weights.Length;
    internal int QuadraticCount => Weights.Length - baseCount;
    internal string? QuadraticPoint => quadratic?.Leaf.Id;

    internal static Network Create(int seed)
    {
        var model = new Network(FivePointGraph.Create(), null);
        var random = new RandomStream(seed, 4);
        foreach (var node in model.nodes) model.Initialize(node, random);
        return model;
    }

    internal Network Fork(string? expansion = null, string? operatorPoint = null, int seed = 0)
    {
        if (quadratic is not null && (expansion is not null || operatorPoint is not null))
            throw new InvalidOperationException("Fork the baseline checkpoint to change topology or operator family.");
        var copy = new Network(expansion is null ? Graph : Graph.Expand(expansion), operatorPoint ?? QuadraticPoint);
        var original = nodes.ToDictionary(n => n.Leaf.Id, StringComparer.Ordinal);
        var random = expansion is null ? null : new RandomStream(seed, 20 + expansion[0] - 'A');
        foreach (var node in copy.nodes)
        {
            if (original.TryGetValue(node.Leaf.Id, out var same))
                Array.Copy(Weights, same.Offset, copy.Weights, node.Offset, node.ParameterCount);
            else
                copy.Initialize(node, random ?? throw new InvalidOperationException("Missing child initialization stream."));
        }

        if (quadratic is not null)
            Array.Copy(Weights, baseCount, copy.Weights, copy.baseCount, QuadraticCount);
        return copy;
    }

    private void Initialize(Node node, RandomStream random)
    {
        int p = node.Offset;
        double scale = 0.9 / Math.Sqrt(node.Inputs.Length);
        for (int o = 0; o < node.Outputs.Length; o++)
        {
            for (int i = 0; i < node.Inputs.Length; i++) Weights[p++] = scale * (2 * random.Uniform() - 1);
            Weights[p++] = 0.15 * (2 * random.Uniform() - 1);
            Weights[p++] = 0.25 * (2 * random.Uniform() - 1);
        }
    }

    internal double Predict(Sample sample)
    {
        values[0] = sample.X0;
        values[1] = sample.X1;
        foreach (var node in nodes)
        {
            int p = node.Offset;
            bool extended = ReferenceEquals(node, quadratic);
            double feature = extended ? Feature(node.Inputs) : 0;
            for (int o = 0; o < node.Outputs.Length; o++)
            {
                int output = node.Outputs[o];
                double z = 0;
                foreach (int input in node.Inputs) z += Weights[p++] * values[input];
                z += Weights[p++];
                double tanh = nonlinear[output] = Math.Tanh(z);
                double result = z + Weights[p++] * tanh;
                if (extended) result += Weights[baseCount + o] * feature;
                values[output] = result;
            }
        }
        return values[target];
    }

    private double Feature(int[] inputs) => values[inputs[0]] * values[inputs[^1]];

    private void Backpropagate(double scale, double[] gradient, double[]? potential = null)
    {
        Array.Clear(adjoints);
        adjoints[target] = scale;
        for (int n = nodes.Length - 1; n >= 0; n--)
        {
            var node = nodes[n];
            int p = node.Offset;
            bool extended = ReferenceEquals(node, quadratic);
            double feature = potential is not null || extended ? Feature(node.Inputs) : 0;
            for (int o = 0; o < node.Outputs.Length; o++)
            {
                int output = node.Outputs[o];
                double adjoint = adjoints[output];
                double tanh = nonlinear[output];
                int bias = p + node.Inputs.Length;
                int amplitude = bias + 1;
                double dz = adjoint * (1 + Weights[amplitude] * (1 - tanh * tanh));
                foreach (int input in node.Inputs)
                {
                    gradient[p] += dz * values[input];
                    adjoints[input] += dz * Weights[p++];
                }
                gradient[bias] += dz;
                gradient[amplitude] += adjoint * tanh;
                p = amplitude + 1;

                if (potential is not null || extended)
                {
                    double derivative = adjoint * feature;
                    if (potential is not null) potential[output - 2] = derivative;
                    if (!extended) continue;
                    gradient[baseCount + o] += derivative;
                    double dc = adjoint * Weights[baseCount + o];
                    int first = node.Inputs[0];
                    int last = node.Inputs[^1];
                    adjoints[first] += dc * values[last];
                    adjoints[last] += dc * values[first];
                }
            }
        }
    }

    internal Linearization Linearize(Sample[] samples, IReadOnlyList<Leaf> candidates)
    {
        var byId = nodes.ToDictionary(n => n.Leaf.Id, StringComparer.Ordinal);
        var blocks = candidates.Select(leaf => (Node: byId[leaf.Id], Matrix: new double[samples.Length, leaf.Outputs])).ToArray();
        var existing = new double[samples.Length, ParameterCount];
        var residual = new double[samples.Length];
        var gradient = new double[ParameterCount];
        var potential = new double[values.Length - 2];
        for (int row = 0; row < samples.Length; row++)
        {
            residual[row] = samples[row].Y - Predict(samples[row]);
            Array.Clear(gradient);
            Backpropagate(1, gradient, potential);
            for (int p = 0; p < gradient.Length; p++) existing[row, p] = gradient[p];
            foreach (var block in blocks)
                for (int o = 0; o < block.Node.Outputs.Length; o++)
                    block.Matrix[row, o] = potential[block.Node.Outputs[o] - 2];
        }
        return new(residual, existing, blocks.ToDictionary(b => b.Node.Leaf.Id, b => b.Matrix, StringComparer.Ordinal));
    }

    internal double[] PredictionGradient(Sample sample)
    {
        var gradient = new double[ParameterCount];
        Predict(sample);
        Backpropagate(1, gradient);
        return gradient;
    }

    internal void Train(Sample[] data, int[] batches, int batchSize, int updates, double rate)
    {
        var gradient = new double[ParameterCount];
        for (int step = 0; step < updates; step++)
        {
            Array.Clear(gradient);
            foreach (int i in batches.AsSpan(step * batchSize, batchSize))
            {
                var sample = data[i];
                Backpropagate(2 * (Predict(sample) - sample.Y) / batchSize, gradient);
            }
            double squaredNorm = 0;
            foreach (double g in gradient) squaredNorm += g * g;
            double stepSize = rate / Math.Max(1, Math.Sqrt(squaredNorm) / 3);
            for (int p = 0; p < gradient.Length; p++) Weights[p] -= stepSize * gradient[p];
        }
    }

    internal int ChangedChildren(Network initial, string? parent) => parent is null ? 0 : nodes.Count(node =>
        node.Leaf.Id.StartsWith(parent + "/", StringComparison.Ordinal) &&
        !Weights.AsSpan(node.Offset, node.ParameterCount).SequenceEqual(initial.Weights.AsSpan(node.Offset, node.ParameterCount)));

    internal int ChangedCoefficients() => Weights.Skip(baseCount).Count(c => c != 0);
}
