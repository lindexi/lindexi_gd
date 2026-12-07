using MathGraph.TenSixFractal;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace MathGraph.TenSixFractal.Tests;

[TestClass]
public class TenSixGraphTests
{
    private static void Check(TenSixGraph g)
    {
        var edges = g.Wires;
        Assert.AreEqual(edges.Count, edges.Select(e => (e.From.Node,e.To.Node)).Distinct().Count());
        Assert.IsFalse(edges.Any(e => e.From.Node == e.To.Node));
        foreach (var v in g.Leaves)
        {
            CollectionAssert.AreEqual(Enumerable.Range(0, v.Forward ? 10 : 6).ToArray(), edges.Where(e => e.To.Node == v.Path).Select(e => e.To.Index).Order().ToArray());
            CollectionAssert.AreEqual(Enumerable.Range(0, v.Forward ? 6 : 10).ToArray(), edges.Where(e => e.From.Node == v.Path).Select(e => e.From.Index).Order().ToArray());
        }
        CollectionAssert.AreEquivalent(Enumerable.Range(1,10).Select(i => $"P{i}").ToArray(), edges.Select(e => e.From.Node).Where(n => n.StartsWith('P')).ToArray());
        CollectionAssert.AreEquivalent(Enumerable.Range(1,6).Select(i => $"Q{i}").ToArray(), edges.Select(e => e.To.Node).Where(n => n.StartsWith('Q')).ToArray());
    }

    [TestMethod]
    public void EveryInitialPointCanExpandAndCollapseExactly()
    {
        var g = new TenSixGraph(); var before = g.Wires.ToArray();
        Assert.AreEqual(112,before.Length);
        foreach (var v in g.Leaves.ToArray())
        {
            g.Expand(v.Path); Check(g);
            Assert.AreEqual(25,g.Leaves.Count());
            g.Collapse(v.Path); CollectionAssert.AreEqual(before,g.Wires.ToArray());
        }
    }

    [DataTestMethod]
    [DataRow("F1", "F1")]
    [DataRow("F1", "R1")]
    [DataRow("R1", "F1")]
    [DataRow("R1", "R1")]
    public void NestedReplacementPreservesIndividualPortIdentity(string parent, string child)
    {
        var g = new TenSixGraph(); g.Expand("root/"+parent);
        string path = $"root/{parent}/{child}";
        bool forward = g.Leaves.Single(v => v.Path==path).Forward;
        var before = g.Wires.ToArray(); g.Expand(path); Check(g);
        Assert.AreEqual(37,g.Leaves.Count());
        var prototype = new TenSixGraph();
        Port Replace(Port p, bool input)
        {
            if (p.Node != path) return p;
            bool useInput = input == forward;
            var local = useInput ? prototype.Wires.Single(e => e.From.Node == $"P{p.Index+1}").To : prototype.Wires.Single(e => e.To.Node == $"Q{p.Index+1}").From;
            return new(path + local.Node[4..],local.Index);
        }
        foreach (var e in before) Assert.IsTrue(g.Wires.Contains(new Wire(Replace(e.From,false),Replace(e.To,true))));
        foreach (var e in prototype.Wires.Where(e => e.From.Node.StartsWith("root/") && e.To.Node.StartsWith("root/")))
        {
            Port Map(Port p) => new(path+p.Node[4..],p.Index);
            var expected = forward ? new Wire(Map(e.From),Map(e.To)) : new Wire(Map(e.To),Map(e.From));
            Assert.IsTrue(g.Wires.Contains(expected));
        }
        g.Collapse(path); CollectionAssert.AreEqual(before,g.Wires.ToArray());
    }

    [TestMethod]
    public void ExpandingAdjacentEndpointsPreservesClosure()
    {
        var g = new TenSixGraph();
        foreach (var v in g.Leaves.ToArray()) g.Expand(v.Path);
        Assert.AreEqual(169,g.Leaves.Count()); Check(g);
    }
}
