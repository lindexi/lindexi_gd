using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace FivePortRewrite.Tests;

[TestClass]
public sealed class FiveGraphTests
{
    private static string[] Wiring(FiveGraph g)=>g.Edges.Select(e=>$"{e.Source.Node}:{e.Source.Slot}>{e.Target.Node}:{e.Target.Slot}").ToArray();
    [TestMethod] public void BaseGraphHasExactlyNineOrderedConnections()
    {
        CollectionAssert.AreEquivalent(new[]{"S0:0>A:0","S1:0>B:0","A:0>C:0","A:1>D:0","B:0>C:1","B:1>D:1","C:0>E:0","D:0>E:1","E:0>T:0"},Wiring(new()));
    }
    [DataTestMethod]
    [DataRow("A","S0:0>A/E:0 A/A:0>C:0 A/B:0>D:0 A/C:0>A/A:0 A/D:0>A/A:1 A/C:1>A/B:0 A/D:1>A/B:1 A/E:0>A/C:0 A/E:1>A/D:0")]
    [DataRow("C","A:0>C/A:0 B:0>C/B:0 C/E:0>E:0 C/A:0>C/C:0 C/A:1>C/D:0 C/B:0>C/C:1 C/B:1>C/D:1 C/C:0>C/E:0 C/D:0>C/E:1")]
    public void ExpansionUsesExactTemplateAndReconnectsOldPorts(string path,string expected)
    {
        var g=new FiveGraph();g.Expand(path);
        var changed=Wiring(g).Where(w=>w.Contains(path+"/",StringComparison.Ordinal)).ToArray();
        CollectionAssert.AreEquivalent(expected.Split(' '),changed);
    }
    [TestMethod] public void ReplacingBothEndsThenANestedPointPreservesSlotIdentity()
    {
        var g=new FiveGraph();g.Expand("C");g.Expand("A");g.Expand("A/A");
        CollectionAssert.Contains(Wiring(g),"A/A/E:0>C/A:0");
        g.Collapse("A");var reference=new FiveGraph();reference.Expand("C");CollectionAssert.AreEquivalent(Wiring(reference),Wiring(g));
    }
    [TestMethod] public void EveryLeafCanExpandForTwoCompleteRoundsAndCollapse()
    {
        var g=new FiveGraph();var original=Wiring(g);
        for(int round=0;round<2;round++) foreach(string id in g.Leaves.ToArray())g.Expand(id);
        Assert.AreEqual(125,g.Leaves.Count());Assert.AreEqual(189,g.Edges.Count);
        foreach(string id in g.Leaves){bool f=g.IsForward(id);
            CollectionAssert.AreEquivalent(Enumerable.Range(0,f?2:1).ToArray(),g.Edges.Where(e=>e.Target.Node==id).Select(e=>e.Target.Slot).ToArray());
            CollectionAssert.AreEquivalent(Enumerable.Range(0,f?1:2).ToArray(),g.Edges.Where(e=>e.Source.Node==id).Select(e=>e.Source.Slot).ToArray());}
        foreach(char n in "ABCDE")g.Collapse(n.ToString());CollectionAssert.AreEqual(original,Wiring(g));
    }
}
