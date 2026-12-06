namespace MathGraph.LayerPlanner;

internal static class PlanWiring
{
    internal static LayerPlan Create(LayerPlannerOptions options, IReadOnlyList<LayerShape> path, int edgeCount, CancellationToken cancellationToken)
    {
        var input = CreateBoundary(0, options.P, isInput: true, cancellationToken);
        var output = CreateBoundary(path.Count + 1, options.Q, isInput: false, cancellationToken);
        var layers = new IReadOnlyList<LayerNode>[path.Count];
        var connections = new List<PortConnection>(edgeCount);
        var previous = input;

        for (int index = 0; index < path.Count; index++)
        {
            var shape = path[index];
            var nodes = new LayerNode[shape.Outputs.Width];
            int nodeIndex = 0;
            foreach (var (degree, count) in shape.Counts)
            {
                for (int i = 0; i < count; i++, nodeIndex++)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    nodes[nodeIndex] = new(new(index + 1, nodeIndex), degree.InputDegree, degree.OutputDegree);
                }
            }

            ConnectSimple(previous, nodes, connections, cancellationToken);
            layers[index] = Array.AsReadOnly(nodes);
            previous = nodes;
        }

        ConnectSimple(previous, output, connections, cancellationToken);
        return new(Array.AsReadOnly(input), Array.AsReadOnly(layers), Array.AsReadOnly(output), connections.AsReadOnly());
    }

    private static LayerNode[] CreateBoundary(int layer, int count, bool isInput, CancellationToken cancellationToken)
    {
        var nodes = new LayerNode[count];
        for (int i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            nodes[i] = new(new(layer, i), isInput ? 0 : 1, isInput ? 1 : 0);
        }
        return nodes;
    }

    private static void ConnectSimple(LayerNode[] left, LayerNode[] right, List<PortConnection> connections, CancellationToken cancellationToken)
    {
        var available = new PriorityQueue<int, (int NegativeRemaining, int Index)>(right.Length);
        for (int i = 0; i < right.Length; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            available.Enqueue(i, (-right[i].InputDegree, i));
        }

        var used = new (int NegativeRemaining, int Index)[left.Max(node => node.OutputDegree)];
        // Bipartite Havel–Hakimi: the exchange argument applies to any chosen left row.
        foreach (var source in left)
        {
            for (int port = 0; port < source.OutputDegree; port++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (!available.TryDequeue(out int target, out var priority))
                    throw new InvalidOperationException();
                int targetPort = right[target].InputDegree + priority.NegativeRemaining;
                connections.Add(new(new(source.Address, port), new(right[target].Address, targetPort)));
                used[port] = (priority.NegativeRemaining + 1, target);
            }

            // Reinsert only after the row is complete, so a pair cannot receive a second edge.
            for (int port = 0; port < source.OutputDegree; port++)
            {
                var priority = used[port];
                if (priority.NegativeRemaining < 0)
                    available.Enqueue(priority.Index, priority);
            }
        }
    }
}
