using System.Globalization;

namespace MathGraph.ReversiblePortFractal.Lib;

/// <summary>The orientation of a module, with propagation in column order.</summary>
public enum Direction { Forward, Reverse }

/// <summary>An ordered input or output port on an actual vertex.</summary>
public readonly record struct Port(string Vertex, int Index);

/// <summary>A directed edge between actual vertex ports.</summary>
public readonly record struct Edge(Port Source, Port Target);

/// <summary>Incident edge counts.</summary>
public readonly record struct Degree(int Incoming, int Outgoing);

/// <summary>A real leaf or an external boundary point.</summary>
public sealed record Vertex(string Path, bool IsExternal, Degree Degree);

/// <summary>Ordered interface of a module, resolved to actual leaves.</summary>
public sealed record Boundary(IReadOnlyList<Port> Inputs, IReadOnlyList<Port> Outputs);

/// <summary>A replaced slot (or root), not a vertex. Columns are in propagation order.</summary>
public sealed record Module(string Path, Direction Direction, IReadOnlyList<IReadOnlyList<string>> Columns, Boundary Boundary);

internal sealed class PortTemplate
{
    internal readonly record struct SlotPort(int Slot, int Index);
    internal readonly record struct Link(SlotPort Source, SlotPort Target);

    internal string[] Names { get; }
    internal int[][] Columns { get; }
    internal Link[] Links { get; }
    internal SlotPort[] Inputs { get; }
    internal SlotPort[] Outputs { get; }
    internal int NameLength { get; }

    internal PortTemplate(int n, int layers)
    {
        int last = (layers - 1) * n;
        Names = new string[last + 1];
        Columns = new int[layers][];
        for (int layer = 0; layer < layers; layer++)
        {
            int start = layer * n;
            int width = layer == layers - 1 ? 1 : n;
            Columns[layer] = new int[width];
            for (int i = 0; i < width; i++)
            {
                int slot = start + i;
                Columns[layer][i] = slot;
                Names[slot] = n == 2 && layers == 3
                    ? ((char)('A' + slot)).ToString()
                    : string.Create(CultureInfo.InvariantCulture, $"{layer + 1}.{i}");
            }
        }
        NameLength = Names.Sum(name => name.Length);

        var links = new List<Link>();
        for (int layer = 0; layer < layers - 1; layer++)
        {
            int start = layer * n;
            int next = start + n;
            for (int i = 0; i < n; i++)
            {
                if (layer % 2 == 0)
                {
                    for (int j = 0; j < n; j++)
                        links.Add(new(new(start + i, j), new(next + j, i)));
                }
                else
                {
                    links.Add(new(new(start + i, 0), next == last ? new(last, i) : new(next + i, 0)));
                }
            }
        }
        Links = links.ToArray();
        Inputs = Enumerable.Range(0, n).Select(i => new SlotPort(i, 0)).ToArray();
        Outputs = [new(last, 0)];
    }

    private PortTemplate(PortTemplate forward)
    {
        Names = forward.Names;
        NameLength = forward.NameLength;
        Columns = Enumerable.Reverse(forward.Columns).ToArray();
        Links = forward.Links.Select(link => new Link(link.Target, link.Source)).ToArray();
        Inputs = forward.Outputs;
        Outputs = forward.Inputs;
    }

    internal PortTemplate Reverse() => new(this);
}
