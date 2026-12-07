namespace FivePortRewrite;

public readonly record struct Port(string Node, int Slot);
public readonly record struct Edge(Port Source, Port Target);

/// <summary>A finite port graph. Module paths describe edits, not extra vertices.</summary>
public sealed class FiveGraph
{
    private static readonly Edge[] Core = [
        new(new("A",0), new("C",0)), new(new("A",1), new("D",0)),
        new(new("B",0), new("C",1)), new(new("B",1), new("D",1)),
        new(new("C",0), new("E",0)), new(new("D",0), new("E",1))];
    private static readonly Edge[] Boundary = [new(new("S0",0),new("A",0)), new(new("S1",0),new("B",0)), new(new("E",0),new("T",0))];
    private readonly List<Edge> edges = [..Core, ..Boundary];
    private readonly HashSet<string> leaves = ["A","B","C","D","E"];
    private readonly Dictionary<string,bool> modules = new(StringComparer.Ordinal);
    public IReadOnlyList<Edge> Edges => edges.AsReadOnly();
    public IEnumerable<string> Leaves => leaves.Order(StringComparer.Ordinal);
    public IEnumerable<string> Modules => modules.Keys.Order(StringComparer.Ordinal);

    /// <summary>True for a 2-in/1-out leaf or a module that replaced such a leaf.</summary>
    public bool IsForward(string path)
    {
        if (modules.TryGetValue(path, out var forward)) return forward;
        if (!leaves.Contains(path)) throw new ArgumentException(null,nameof(path));
        return (edges.Count(e => e.Target.Node == path), edges.Count(e => e.Source.Node == path)) switch
        { (2,1) => true, (1,2) => false, _ => throw new InvalidOperationException() };
    }

    /// <summary>Splice a fresh copy directly into the actual incident edges.</summary>
    public void Expand(string path)
    {
        if (!leaves.Contains(path)) throw new ArgumentException(null,nameof(path));
        bool forward = IsForward(path);
        Port Child(Port p) => new(path + "/" + p.Node,p.Slot);
        Port Splice(Port p, bool input) => p.Node != path ? p :
            Child(new((input == forward) ? (p.Slot == 0 ? "A" : "B") : "E",0));
        for (int i=0; i<edges.Count; i++)
        {
            var e=edges[i]; edges[i]=new(Splice(e.Source,false),Splice(e.Target,true));
        }
        foreach (var e in Core) edges.Add(forward ? new(Child(e.Source),Child(e.Target)) : new(Child(e.Target),Child(e.Source)));
        leaves.Remove(path);
        foreach (char name in "ABCDE") leaves.Add(path + "/" + name);
        modules.Add(path,forward);
    }

    /// <summary>Contract the chosen subtree while preserving edits in other modules.</summary>
    public void Collapse(string path)
    {
        if (!modules.ContainsKey(path)) throw new ArgumentException(null,nameof(path));
        string prefix=path+"/";
        foreach (string id in modules.Keys.Where(id => id == path || id.StartsWith(prefix,StringComparison.Ordinal)).OrderByDescending(id => id.Length).ToArray())
        {
            string start=id+"/";
            bool Inside(Port p) => p.Node.StartsWith(start,StringComparison.Ordinal);
            Port Contract(Port p) => Inside(p) ? new(id,p.Node == start+"B" ? 1 : 0) : p;
            edges.RemoveAll(e => Inside(e.Source) && Inside(e.Target));
            for (int i=0;i<edges.Count;i++)
            {
                var e=edges[i]; edges[i]=new(Contract(e.Source),Contract(e.Target));
            }
            foreach(char name in "ABCDE") leaves.Remove(start+name);
            leaves.Add(id); modules.Remove(id);
        }
    }
}
