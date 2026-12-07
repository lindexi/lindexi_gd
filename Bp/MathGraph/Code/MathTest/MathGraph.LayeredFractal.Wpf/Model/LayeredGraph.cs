using System;
using System.Collections.Generic;

namespace MathGraph.LayeredFractal.Wpf.Model;

/// <summary>A real leaf or an external boundary vertex.</summary>
public sealed record Vertex(string Id, bool IsBoundary);

/// <summary>A zero-based input or output port on a vertex.</summary>
public sealed record Port(string VertexId, int Index);

/// <summary>A directed connection from an output port to an input port.</summary>
public sealed record Edge(Port Source, Port Target);

/// <summary>The number of input and output ports.</summary>
public readonly record struct Degree(int Incoming, int Outgoing);

/// <summary>The orientation used when expanding a vertex.</summary>
public enum Direction { Forward, Reverse }

/// <summary>An eleven-vertex layered graph with recursive, port-preserving replacement.</summary>
public sealed class LayeredGraph
{
    private static readonly string[] Names = ["A", "B", "X", "Y", "Z", "P", "Q", "R", "U", "V", "W"];
    private static readonly (int Source, int Target)[] Links =
    [
        (0, 2), (0, 4), (1, 3), (1, 4),
        (2, 5), (2, 6), (3, 5), (3, 7), (4, 6),
        (5, 8), (6, 9), (7, 8), (7, 9),
        (8, 10), (9, 10),
    ];

    private static readonly Degree ForwardDegree = new(2, 1);
    private static readonly Degree ReverseDegree = new(1, 2);
    private static readonly Degree[] ForwardDegrees = BuildForwardDegrees();

    private Snapshot snapshot;

    /// <summary>Creates the forward graph with external vertices S0, S1 and T.</summary>
    public LayeredGraph() => snapshot = BuildSnapshot(new(StringComparer.Ordinal));

    /// <summary>Gets the visible leaves and external vertices, excluding expanded containers.</summary>
    public IReadOnlyList<Vertex> Vertices => snapshot.Vertices;

    /// <summary>Gets the edges between visible vertex ports.</summary>
    public IReadOnlyList<Edge> Edges => snapshot.Edges;

    /// <summary>Gets the stable paths of expanded containers, excluding the root.</summary>
    public IReadOnlyList<string> ExpandedPaths => snapshot.ExpandedPaths;

    /// <summary>Gets the port counts for a visible vertex or an expanded container, including the root.</summary>
    public Degree GetDegree(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return snapshot.Degrees.TryGetValue(path, out var degree)
            ? degree
            : throw new ArgumentException(null, nameof(path));
    }

    /// <summary>Gets the orientation of a leaf or container; external vertices have no orientation.</summary>
    public Direction GetDirection(string path)
    {
        var degree = GetDegree(path);
        if (degree == ForwardDegree)
            return Direction.Forward;
        if (degree == ReverseDegree)
            return Direction.Reverse;
        throw new ArgumentException(null, nameof(path));
    }

    /// <summary>Replaces a visible real leaf with a module of the same port counts.</summary>
    public void Expand(string path)
    {
        _ = GetDirection(path);
        if (path == "root")
            throw new ArgumentException(null, nameof(path));

        var expanded = new HashSet<string>(snapshot.ExpandedPaths, StringComparer.Ordinal);
        if (!expanded.Add(path))
            throw new ArgumentException(null, nameof(path));

        snapshot = BuildSnapshot(expanded);
    }

    /// <summary>Restores a container's original leaf and removes all expansions inside it.</summary>
    public void Collapse(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        var expanded = new HashSet<string>(snapshot.ExpandedPaths, StringComparer.Ordinal);
        if (!expanded.Remove(path))
            throw new ArgumentException(null, nameof(path));

        string prefix = path + "/";
        expanded.RemoveWhere(candidate => candidate.StartsWith(prefix, StringComparison.Ordinal));
        snapshot = BuildSnapshot(expanded);
    }

    private static Degree[] BuildForwardDegrees()
    {
        var degrees = new Degree[Names.Length];
        degrees[0] = degrees[1] = new(1, 0);
        degrees[^1] = new(0, 1);
        foreach (var (source, target) in Links)
        {
            degrees[source] = degrees[source] with { Outgoing = degrees[source].Outgoing + 1 };
            degrees[target] = degrees[target] with { Incoming = degrees[target].Incoming + 1 };
        }

        return degrees;
    }

    private static Snapshot BuildSnapshot(HashSet<string> expanded)
    {
        var vertices = new List<Vertex> { new("S0", true), new("S1", true), new("T", true) };
        var edges = new List<Edge>();
        var paths = new List<string>(expanded.Count);
        var degrees = new Dictionary<string, Degree>(StringComparer.Ordinal)
        {
            ["S0"] = new(0, 1),
            ["S1"] = new(0, 1),
            ["T"] = new(1, 0),
            ["root"] = ForwardDegree,
        };

        var root = BuildModule("root", reverse: false);
        edges.Add(new(new("S0", 0), root.Input));
        edges.Add(new(new("S1", 0), root.Extra));
        edges.Add(new(root.Output, new("T", 0)));
        return new(vertices.AsReadOnly(), edges.AsReadOnly(), paths.AsReadOnly(), degrees);

        Boundary BuildModule(string path, bool reverse)
        {
            var children = new Boundary[Names.Length];
            for (int i = 0; i < children.Length; i++)
            {
                string child = path + "/" + Names[i];
                var forward = ForwardDegrees[i];
                var degree = reverse ? new Degree(forward.Outgoing, forward.Incoming) : forward;
                degrees.Add(child, degree);
                if (expanded.Contains(child))
                {
                    paths.Add(child);
                    children[i] = BuildModule(child, reverse: degree == ReverseDegree);
                }
                else
                {
                    vertices.Add(new(child, false));
                    var first = new Port(child, 0);
                    children[i] = new(first, first, new(child, 1));
                }
            }

            var incoming = new int[Names.Length];
            var outgoing = new int[Names.Length];
            // Use forward link order for both orientations so reversal preserves each port index.
            foreach (var (source, target) in Links)
            {
                int output = outgoing[source]++;
                int input = incoming[target]++;
                edges.Add(reverse
                    ? new(children[target].GetOutput(input), children[source].GetInput(output))
                    : new(children[source].GetOutput(output), children[target].GetInput(input)));
            }

            return reverse
                ? new(children[^1].Input, children[0].Output, children[1].Output)
                : new(children[0].Input, children[^1].Output, children[1].Input);
        }
    }

    // Port 1 is an input in a forward module and an output in a reverse module.
    private readonly record struct Boundary(Port Input, Port Output, Port Extra)
    {
        internal Port GetInput(int index) => index == 0 ? Input : Extra;
        internal Port GetOutput(int index) => index == 0 ? Output : Extra;
    }

    private sealed record Snapshot(
        IReadOnlyList<Vertex> Vertices,
        IReadOnlyList<Edge> Edges,
        IReadOnlyList<string> ExpandedPaths,
        Dictionary<string, Degree> Degrees);
}
