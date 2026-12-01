namespace MathGraph.RidgeSingleScore;

internal readonly record struct Sample(double X0, double X1, double Y);
internal sealed record LeafTrace(double[] Inputs, double[] Outputs);

internal sealed class Network
{
    private sealed record Node(Leaf Leaf, int[] Inputs, int[] Outputs, int Offset)
    {
        internal int ParameterCount => Outputs.Length * (Inputs.Length + 2);
    }

    private readonly FivePointGraph? graph;
    private readonly Node[] nodes;
    private readonly int[] targets;
    private readonly double[] values;
    private readonly double[] nonlinear;
    private readonly double[] adjoints;
    private readonly double[] weights;

    private Network(FivePointGraph graph) : this(graph.Leaves,
        graph.Edges.Where(e => e.From.Vertex is not ("S0" or "S1") && e.To.Vertex != "T"),
        [[graph.Edges.Single(e => e.From == new Port("S0", 0)).To], [graph.Edges.Single(e => e.From == new Port("S1", 0)).To]],
        [graph.Edges.Single(e => e.To == new Port("T", 0)).From])
    {
        this.graph = graph;
    }

    private Network(IReadOnlyList<Leaf> leaves, IEnumerable<Edge> edges, Port[][] inputs, Port[] outputs)
    {
        var available = new Dictionary<Port, int>();
        var inputSlots = inputs.SelectMany((ports, index) => ports.Select(port => (port, index)))
            .ToDictionary(x => x.port, x => x.index);
        var sources = edges.ToDictionary(e => e.To, e => e.From);
        var pending = leaves.ToList();
        var sorted = new List<Node>();
        int slots = inputs.Length;
        int parameterCount = 0;
        while (pending.Count > 0)
        {
            int ready = pending.FindIndex(l => Enumerable.Range(0, l.Inputs).All(i => HasInput(new(l.Id, i))));
            if (ready < 0) throw new InvalidOperationException("The graph is not acyclic.");
            var leaf = pending[ready];
            pending.RemoveAt(ready);
            var nodeInputs = Enumerable.Range(0, leaf.Inputs).Select(i =>
            {
                var port = new Port(leaf.Id, i);
                return inputSlots.TryGetValue(port, out int slot) ? slot : available[sources[port]];
            }).ToArray();
            var nodeOutputs = new int[leaf.Outputs];
            for (int o = 0; o < nodeOutputs.Length; o++) available.Add(new(leaf.Id, o), nodeOutputs[o] = slots++);
            var node = new Node(leaf, nodeInputs, nodeOutputs, parameterCount);
            sorted.Add(node);
            parameterCount += node.ParameterCount;
        }

        nodes = sorted.ToArray();
        targets = outputs.Select(port => available[port]).ToArray();
        weights = new double[parameterCount];
        values = new double[slots];
        nonlinear = new double[slots];
        adjoints = new double[slots];

        bool HasInput(Port port) => inputSlots.ContainsKey(port) || available.ContainsKey(sources[port]);
    }

    internal FivePointGraph Graph => graph ?? throw new InvalidOperationException("A local module has no task graph.");
    internal int ParameterCount => weights.Length;
    internal ReadOnlySpan<double> Weights => weights;

    internal static Network Create(int seed)
    {
        var model = new Network(FivePointGraph.Create());
        var random = new RandomStream(seed, Experiment.RootInitializationDomain);
        foreach (var node in model.nodes) model.Initialize(node, random);
        return model;
    }

    internal Network Fork()
    {
        var copy = new Network(Graph);
        weights.CopyTo(copy.weights, 0);
        return copy;
    }

    internal Network Expand(string point, int seed, Module module)
    {
        var copy = new Network(Graph.Replace(point, module));
        var original = nodes.ToDictionary(n => n.Leaf.Id, StringComparer.Ordinal);
        var replacement = copy.nodes.ToDictionary(n => n.Leaf.Id, StringComparer.Ordinal);
        foreach (var node in copy.nodes)
            if (original.TryGetValue(node.Leaf.Id, out var same))
                Array.Copy(weights, same.Offset, copy.weights, node.Offset, node.ParameterCount);

        // Draw by relative template name, independent of the host graph's topological order.
        var random = new RandomStream(seed, Experiment.ReplacementInitializationDomain);
        foreach (var leaf in module.Leaves) copy.Initialize(replacement[leaf.Id], random);
        return copy;
    }

    internal Network ExtractChildren(Module module)
    {
        var child = new Network(module.Leaves, module.Edges, module.Inputs, module.Outputs);
        foreach (var node in child.nodes)
            ParametersAt(node.Leaf.Id).CopyTo(child.ParametersAt(node.Leaf.Id));
        return child;
    }

    internal void InstallChildren(Network child)
    {
        foreach (var node in child.nodes)
            child.ParametersAt(node.Leaf.Id).CopyTo(ParametersAt(node.Leaf.Id));
    }

    internal Span<double> ParametersAt(string point)
    {
        var node = nodes.Single(n => n.Leaf.Id == point);
        return weights.AsSpan(node.Offset, node.ParameterCount);
    }

    private void Initialize(Node node, RandomStream random)
    {
        int p = node.Offset;
        double scale = 0.9 / Math.Sqrt(node.Inputs.Length);
        for (int o = 0; o < node.Outputs.Length; o++)
        {
            for (int i = 0; i < node.Inputs.Length; i++) weights[p++] = scale * (2 * random.Uniform() - 1);
            weights[p++] = 0.15 * (2 * random.Uniform() - 1);
            weights[p++] = 0.25 * (2 * random.Uniform() - 1);
        }
    }

    internal double Predict(Sample sample)
    {
        values[0] = sample.X0;
        values[1] = sample.X1;
        Forward();
        return values[targets[0]];
    }

    internal double PredictWithOutputPerturbation(Sample sample, string point, double delta)
    {
        var output = nodes.Single(node => node.Leaf.Id == point).Outputs[0];
        values[0] = sample.X0;
        values[1] = sample.X1;
        Forward(output, delta);
        return values[targets[0]];
    }

    internal LeafTrace[] Trace(string point, Sample[] data)
    {
        var node = nodes.Single(n => n.Leaf.Id == point);
        return data.Select(sample =>
        {
            Predict(sample);
            return new LeafTrace(ReadSlots(node.Inputs), ReadSlots(node.Outputs));
        }).ToArray();
    }

    internal LeafObservation[][] ObserveLoss(ReadOnlySpan<Sample> data)
    {
        var candidates = SingleScore.Points.Select(point => nodes.Single(node => node.Leaf.Id == point)).ToArray();
        var traces = new LeafObservation[candidates.Length][];
        for (int p = 0; p < traces.Length; p++) traces[p] = new LeafObservation[data.Length];
        for (int i = 0; i < data.Length; i++)
        {
            double residual = Predict(data[i]) - data[i].Y;
            Array.Clear(adjoints);
            adjoints[targets[0]] = residual;
            Backpropagate(null);
            for (int p = 0; p < candidates.Length; p++)
            {
                var node = candidates[p];
                int output = node.Outputs[0];
                traces[p][i] = new(values[node.Inputs[0]], values[node.Inputs[1]], values[output], adjoints[output]);
            }
        }
        return traces;
    }

    internal double[] PredictPorts(double[] inputs)
    {
        inputs.CopyTo(values, 0);
        Forward();
        return ReadSlots(targets);
    }

    private double[] ReadSlots(int[] slots) => slots.Select(i => values[i]).ToArray();

    private void Forward(int perturbSlot = -1, double delta = 0)
    {
        foreach (var node in nodes)
        {
            int p = node.Offset;
            for (int o = 0; o < node.Outputs.Length; o++)
            {
                int output = node.Outputs[o];
                double z = 0;
                foreach (int input in node.Inputs) z += weights[p++] * values[input];
                z += weights[p++];
                double tanh = nonlinear[output] = Math.Tanh(z);
                values[output] = z + weights[p++] * tanh;
                if (output == perturbSlot) values[output] += delta;
            }
        }
    }

    private void Backpropagate(double[]? gradient)
    {
        for (int n = nodes.Length - 1; n >= 0; n--)
        {
            var node = nodes[n];
            int p = node.Offset;
            for (int o = 0; o < node.Outputs.Length; o++)
            {
                int output = node.Outputs[o];
                double adjoint = adjoints[output];
                double tanh = nonlinear[output];
                int bias = p + node.Inputs.Length;
                int amplitude = bias + 1;
                double dz = adjoint * (1 + weights[amplitude] * (1 - tanh * tanh));
                foreach (int input in node.Inputs)
                {
                    if (gradient is not null) gradient[p] += dz * values[input];
                    adjoints[input] += dz * weights[p++];
                }
                if (gradient is not null)
                {
                    gradient[bias] += dz;
                    gradient[amplitude] += adjoint * tanh;
                }
                p = amplitude + 1;
            }
        }
    }

    private void AccumulateLocalGradient(LeafTrace sample, double[] gradient, int batchSize)
    {
        sample.Inputs.CopyTo(values, 0);
        Forward();
        Array.Clear(adjoints);
        for (int i = 0; i < targets.Length; i++)
        {
            int slot = targets[i];
            adjoints[slot] = 2 * (values[slot] - sample.Outputs[i]) / (batchSize * targets.Length);
        }
        Backpropagate(gradient);
    }

    internal void Train(Sample[] data, ReadOnlySpan<int> batches, int batchSize, int updates, double rate)
    {
        var gradient = new double[ParameterCount];
        for (int step = 0; step < updates; step++)
        {
            Array.Clear(gradient);
            foreach (int i in batches.Slice(step * batchSize, batchSize))
            {
                var sample = data[i];
                double scale = 2 * (Predict(sample) - sample.Y) / batchSize;
                Array.Clear(adjoints);
                adjoints[targets[0]] = scale;
                Backpropagate(gradient);
            }
            ApplyGradient(gradient, rate);
        }
    }

    internal void TrainLocal(LeafTrace[] data, int[] batches, int batchSize, int updates, double rate)
    {
        var gradient = new double[ParameterCount];
        for (int step = 0; step < updates; step++)
        {
            Array.Clear(gradient);
            foreach (int i in batches.AsSpan(step * batchSize, batchSize))
                AccumulateLocalGradient(data[i], gradient, batchSize);
            ApplyGradient(gradient, rate);
        }
    }

    private void ApplyGradient(double[] gradient, double rate)
    {
        double squaredNorm = 0;
        foreach (double g in gradient) squaredNorm += g * g;
        double stepSize = rate / Math.Max(1, Math.Sqrt(squaredNorm) / Experiment.Clip);
        for (int p = 0; p < gradient.Length; p++) weights[p] -= stepSize * gradient[p];
    }
}
