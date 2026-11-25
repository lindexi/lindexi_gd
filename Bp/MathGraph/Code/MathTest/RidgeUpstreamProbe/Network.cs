namespace MathGraph.RidgeUpstreamProbe;

internal readonly record struct Sample(double X0, double X1, double Y);
internal sealed record LeafTrace(double[] Inputs, double[] Outputs);
internal enum TrainMask { All, COnly, UpstreamAndC }

internal sealed class Network
{
    private sealed record Node(Leaf Leaf, int[] Inputs, int[] Outputs, int Offset)
    {
        internal int ParameterCount => Outputs.Length * (Inputs.Length + 2);
    }

    private readonly FivePointGraph? graph;
    private readonly Node[] nodes;
    private readonly Node? e;
    private readonly Node? quadratic;
    private readonly int baseCount;
    private readonly int[] targets;
    private readonly double[] values;
    private readonly double[] nonlinear;
    private readonly double[] adjoints;
    private readonly double[] weights;

    private Network(FivePointGraph graph, bool quadraticE = false) : this(graph.Leaves,
        graph.Edges.Where(e => e.From.Vertex is not ("S0" or "S1") && e.To.Vertex != "T"),
        [graph.Edges.Single(e => e.From == new Port("S0", 0)).To, graph.Edges.Single(e => e.From == new Port("S1", 0)).To],
        [graph.Edges.Single(e => e.To == new Port("T", 0)).From])
    {
        this.graph = graph;
        if (quadraticE)
        {
            quadratic = OriginalE;
            weights = new double[baseCount + 1];
        }
    }

    private Network(IReadOnlyList<Leaf> leaves, IEnumerable<Edge> edges, Port[] inputs, Port[] outputs)
    {
        var available = new Dictionary<Port, int>();
        var inputSlots = inputs.Select((port, index) => (port, index)).ToDictionary(x => x.port, x => x.index);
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
        e = nodes.SingleOrDefault(node => node.Leaf.Id == Experiment.FixedPoint);
        targets = outputs.Select(port => available[port]).ToArray();
        baseCount = parameterCount;
        weights = new double[baseCount];
        values = new double[slots];
        nonlinear = new double[slots];
        adjoints = new double[slots];

        bool HasInput(Port port) => inputSlots.ContainsKey(port) || available.ContainsKey(sources[port]);
    }

    private Node OriginalE => e ?? throw new InvalidOperationException("The graph has no original E leaf.");
    internal FivePointGraph Graph => graph ?? throw new InvalidOperationException("A local module has no task graph.");
    internal int ParameterCount => weights.Length;
    internal Span<double> Weights => weights;

    internal static Network Create(int seed)
    {
        var model = new Network(FivePointGraph.Create());
        var random = new RandomStream(seed, Experiment.RootInitializationDomain);
        foreach (var node in model.nodes) model.Initialize(node, random);
        return model;
    }

    internal Network Fork(bool quadraticE = false)
    {
        var copy = new Network(Graph, quadraticE || quadratic is not null);
        weights.CopyTo(copy.weights, 0);
        return copy;
    }

    internal Network ExpandE(int seed)
    {
        if (quadratic is not null) throw new InvalidOperationException("Expand the baseline checkpoint only.");
        var copy = new Network(Graph.ExpandE());
        var original = nodes.ToDictionary(n => n.Leaf.Id, StringComparer.Ordinal);
        var random = new RandomStream(seed, Experiment.ReplacementInitializationDomain);
        foreach (var node in copy.nodes)
        {
            if (original.TryGetValue(node.Leaf.Id, out var same))
                Array.Copy(weights, same.Offset, copy.weights, node.Offset, node.ParameterCount);
            else
                copy.Initialize(node, random);
        }
        return copy;
    }

    internal Network ExtractChildren()
    {
        var module = FivePointGraph.Template(Experiment.FixedPoint + "/");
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

    private Span<double> ParametersAt(string point)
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

    internal ProbeSample ProbeAtE(Sample sample)
    {
        double prediction = Predict(sample);
        return new(Feature(OriginalE), sample.Y - prediction);
    }

    internal LeafTrace[] TraceE(Sample[] data)
    {
        var node = OriginalE;
        return data.Select(sample =>
        {
            Predict(sample);
            return new LeafTrace(ReadSlots(node.Inputs), ReadSlots(node.Outputs));
        }).ToArray();
    }

    internal double[] PredictPorts(double[] inputs)
    {
        inputs.CopyTo(values, 0);
        Forward();
        return ReadSlots(targets);
    }

    private double[] ReadSlots(int[] slots) => slots.Select(i => values[i]).ToArray();
    private double Feature(Node node) => values[node.Inputs[0]] * values[node.Inputs[1]];

    private void Forward()
    {
        foreach (var node in nodes)
        {
            int p = node.Offset;
            foreach (int output in node.Outputs)
            {
                double z = 0;
                foreach (int input in node.Inputs) z += weights[p++] * values[input];
                z += weights[p++];
                double tanh = nonlinear[output] = Math.Tanh(z);
                double result = z + weights[p++] * tanh;
                if (ReferenceEquals(node, quadratic) && weights[baseCount] != 0)
                    result += weights[baseCount] * Feature(node);
                values[output] = result;
            }
        }
    }

    private void Backpropagate(double[] gradient)
    {
        for (int n = nodes.Length - 1; n >= 0; n--)
        {
            var node = nodes[n];
            int p = node.Offset;
            foreach (int output in node.Outputs)
            {
                double adjoint = adjoints[output];
                double tanh = nonlinear[output];
                int bias = p + node.Inputs.Length;
                int amplitude = bias + 1;
                double dz = adjoint * (1 + weights[amplitude] * (1 - tanh * tanh));
                foreach (int input in node.Inputs)
                {
                    gradient[p] += dz * values[input];
                    adjoints[input] += dz * weights[p++];
                }
                gradient[bias] += dz;
                gradient[amplitude] += adjoint * tanh;
                p = amplitude + 1;

                if (!ReferenceEquals(node, quadratic)) continue;
                gradient[baseCount] += adjoint * Feature(node);
                double dc = adjoint * weights[baseCount];
                int first = node.Inputs[0];
                int last = node.Inputs[1];
                adjoints[first] += dc * values[last];
                adjoints[last] += dc * values[first];
            }
        }
    }

    internal void TaskGradient(Sample[] data, ReadOnlySpan<int> batch, double[] gradient)
    {
        Array.Clear(gradient);
        foreach (int i in batch)
        {
            var sample = data[i];
            double scale = 2 * (Predict(sample) - sample.Y) / batch.Length;
            Array.Clear(adjoints);
            adjoints[targets[0]] = scale;
            Backpropagate(gradient);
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

    internal void Train(Sample[] data, ReadOnlySpan<int> batches, int batchSize, double rate, TrainMask mask = TrainMask.All)
    {
        if (mask != TrainMask.All && quadratic is null)
            throw new InvalidOperationException("A probe mask requires a quadratic E.");

        (int start, int length) = mask switch
        {
            TrainMask.All => (0, 0),
            TrainMask.COnly => (0, baseCount),
            TrainMask.UpstreamAndC => (OriginalE.Offset, OriginalE.ParameterCount),
            _ => throw new ArgumentOutOfRangeException(nameof(mask))
        };

        var gradient = new double[ParameterCount];
        for (int offset = 0; offset < batches.Length; offset += batchSize)
        {
            // Both probes run identical full backpropagation before touching the mask.
            TaskGradient(data, batches.Slice(offset, batchSize), gradient);
            gradient.AsSpan(start, length).Clear();
            ApplyGradient(gradient, rate, start, start + length);
        }
    }

    internal void TrainLocal(LeafTrace[] data, ReadOnlySpan<int> batches, int batchSize, double rate)
    {
        var gradient = new double[ParameterCount];
        for (int offset = 0; offset < batches.Length; offset += batchSize)
        {
            Array.Clear(gradient);
            foreach (int i in batches.Slice(offset, batchSize))
                AccumulateLocalGradient(data[i], gradient, batchSize);
            ApplyGradient(gradient, rate, 0, 0);
        }
    }

    private void ApplyGradient(double[] gradient, double rate, int frozenStart, int frozenEnd)
    {
        double squaredNorm = 0;
        foreach (double g in gradient) squaredNorm += g * g;
        double stepSize = rate / Math.Max(1, Math.Sqrt(squaredNorm) / Experiment.Clip);
        for (int p = 0; p < frozenStart; p++) weights[p] -= stepSize * gradient[p];
        for (int p = frozenEnd; p < gradient.Length; p++) weights[p] -= stepSize * gradient[p];
    }
}
