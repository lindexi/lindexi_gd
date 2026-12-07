using System;
using System.Collections.Generic;
using System.Globalization;

namespace MathGraph.OddNodeFractal.Wpf.Model;

/// <summary>A real leaf or one of the three external vertices.</summary>
public sealed record Vertex(string Id, bool IsBoundary);

/// <summary>An ordered input or output on a vertex.</summary>
public sealed record Port(string VertexId, int Index);

/// <summary>A directed connection between two ports.</summary>
public sealed record Edge(Port Source, Port Target);

/// <summary>The incoming and outgoing arity of a vertex.</summary>
public readonly record struct Degree(int Incoming, int Outgoing);

/// <summary>A finite graph with reversible, port-preserving leaf replacements.</summary>
public sealed class OddGraph
{
    private readonly Degree[] forwardDegrees;
    private readonly Link[] forwardLinks;
    private readonly string[] childSuffixes;
    private readonly int last;
    private Snapshot snapshot;

    /// <summary>Creates a forward graph with an odd number of real vertices, at least three.</summary>
    public OddGraph(int nodeCount)
    {
        if (nodeCount < 3 || nodeCount % 2 == 0)
            throw new ArgumentOutOfRangeException(nameof(nodeCount));

        NodeCount = nodeCount;
        last = nodeCount - 1;
        forwardDegrees = new Degree[nodeCount];
        childSuffixes = new string[nodeCount];
        for (int i = 0; i < nodeCount; i++)
            childSuffixes[i] = "/" + i.ToString(CultureInfo.InvariantCulture);

        forwardLinks = BuildForwardTemplate();
        snapshot = BuildSnapshot(new(StringComparer.Ordinal));
    }

    /// <summary>Gets the number of real children in each template, including the root template.</summary>
    public int NodeCount { get; }

    /// <summary>Gets the current leaves and external vertices; expanded containers are excluded.</summary>
    public IReadOnlyList<Vertex> Vertices => snapshot.Vertices;

    /// <summary>Gets the current edges between actual vertex ports.</summary>
    public IReadOnlyList<Edge> Edges => snapshot.Edges;

    /// <summary>Gets the paths of the currently expanded containers, excluding the root.</summary>
    public IReadOnlyCollection<string> ExpandedPaths => snapshot.ExpandedPaths;

    /// <summary>Replaces a real leaf with the template matching its degree.</summary>
    public void Expand(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        if (!snapshot.Degrees.TryGetValue(path, out var degree) || degree.Incoming == 0 || degree.Outgoing == 0)
            throw new ArgumentException(null, nameof(path));

        var expanded = new HashSet<string>(snapshot.ExpandedPaths, StringComparer.Ordinal) { path };
        snapshot = BuildSnapshot(expanded);
    }

    /// <summary>Restores the original leaf and removes all expansions inside the container.</summary>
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

    /// <summary>Gets the incident degree of a current vertex, including external vertices.</summary>
    public Degree GetDegree(string path)
    {
        ArgumentNullException.ThrowIfNull(path);
        return snapshot.Degrees.TryGetValue(path, out var degree)
            ? degree
            : throw new ArgumentException(null, nameof(path));
    }

    private Link[] BuildForwardTemplate()
    {
        var links = new List<Link>();
        int left;
        int right;
        if (NodeCount == 3)
        {
            AddLink(0, 1);
            left = 0;
            right = 1;
        }
        else
        {
            AddLink(0, 2);
            AddLink(0, 3);
            AddLink(1, 2);
            AddLink(1, 3);
            left = 2;
            right = 3;
        }

        // Extend the two paths before they merge. Each new pair adds one split and one merge.
        for (int next = 4; next < last; next += 2)
        {
            AddLink(left, next);
            AddLink(right, next + 1);
            AddLink(next, next + 1);
            left = next;
            right = next + 1;
        }

        AddLink(left, last);
        AddLink(right, last);
        forwardDegrees[0] = forwardDegrees[0] with { Incoming = forwardDegrees[0].Incoming + 1 };
        forwardDegrees[1] = forwardDegrees[1] with { Incoming = forwardDegrees[1].Incoming + 1 };
        forwardDegrees[last] = forwardDegrees[last] with { Outgoing = 1 };
        return links.ToArray();

        void AddLink(int source, int target)
        {
            var sourceDegree = forwardDegrees[source];
            var targetDegree = forwardDegrees[target];
            links.Add(new(source, sourceDegree.Outgoing, target, targetDegree.Incoming));
            forwardDegrees[source] = sourceDegree with { Outgoing = sourceDegree.Outgoing + 1 };
            forwardDegrees[target] = targetDegree with { Incoming = targetDegree.Incoming + 1 };
        }
    }

    private Snapshot BuildSnapshot(HashSet<string> expanded)
    {
        var vertices = new List<Vertex>();
        var edges = new List<Edge>();
        var paths = new List<string>(expanded.Count);
        var degrees = new Dictionary<string, Degree>(StringComparer.Ordinal);
        AddVertex("S0", new(0, 1), isBoundary: true);
        AddVertex("S1", new(0, 1), isBoundary: true);
        AddVertex("T", new(1, 0), isBoundary: true);

        var root = BuildModule("root", reverse: false);
        edges.Add(new(new("S0", 0), root.Input));
        edges.Add(new(new("S1", 0), root.Extra));
        edges.Add(new(root.Output, new("T", 0)));
        return new(vertices.AsReadOnly(), edges.AsReadOnly(), paths.AsReadOnly(), degrees);

        void AddVertex(string id, Degree degree, bool isBoundary = false)
        {
            vertices.Add(new(id, isBoundary));
            degrees.Add(id, degree);
        }

        Boundary BuildModule(string path, bool reverse)
        {
            var children = new Boundary[NodeCount];
            for (int i = 0; i < children.Length; i++)
            {
                string child = path + childSuffixes[i];
                var forward = forwardDegrees[i];
                var degree = reverse ? new Degree(forward.Outgoing, forward.Incoming) : forward;
                if (expanded.Contains(child))
                {
                    paths.Add(child);
                    children[i] = BuildModule(child, reverse: degree.Incoming == 1);
                }
                else
                {
                    AddVertex(child, degree);
                    children[i] = new(new(child, 0), new(child, 0), new(child, 1));
                }
            }

            // Reversing a link swaps its endpoints, including the original port indices.
            foreach (var link in forwardLinks)
            {
                edges.Add(reverse
                    ? new(children[link.Target].GetOutput(link.TargetIndex), children[link.Source].GetInput(link.SourceIndex))
                    : new(children[link.Source].GetOutput(link.SourceIndex), children[link.Target].GetInput(link.TargetIndex)));
            }

            int first = forwardDegrees[0].Incoming - 1;
            int second = forwardDegrees[1].Incoming - 1;
            return reverse
                ? new(children[last].Input, children[0].GetOutput(first), children[1].GetOutput(second))
                : new(children[0].GetInput(first), children[last].Output, children[1].GetInput(second));
        }
    }

    private readonly record struct Link(int Source, int SourceIndex, int Target, int TargetIndex);

    // Extra is input 1 for a merge and output 1 for a split.
    private readonly record struct Boundary(Port Input, Port Output, Port Extra)
    {
        internal Port GetInput(int index) => index == 0 ? Input : Extra;
        internal Port GetOutput(int index) => index == 0 ? Output : Extra;
    }

    private sealed record Snapshot(
        IReadOnlyList<Vertex> Vertices,
        IReadOnlyList<Edge> Edges,
        IReadOnlyCollection<string> ExpandedPaths,
        Dictionary<string, Degree> Degrees);
}
