using Microsoft.VisualStudio.TestTools.UnitTesting;
using Reference = MathGraph.ReversibleFractal.Wpf.Model.ReversibleGraph;

namespace FivePortRewrite.Comparison;

[TestClass]
public class ReferenceComparisonTests
{
    private static string Normalize(string id) => id.StartsWith("root/",StringComparison.Ordinal) ? id[5..] : id;
    private static void Compare(Reference reference, FiveGraph actual)
    {
        CollectionAssert.AreEquivalent(reference.Edges.Select(e => new Edge(new(Normalize(e.Source.VertexId),e.Source.Index),new(Normalize(e.Target.VertexId),e.Target.Index))).ToArray(),actual.Edges.ToArray());
        CollectionAssert.AreEquivalent(reference.Vertices.Where(v=>!v.IsBoundary).Select(v=>Normalize(v.Id)).ToArray(),actual.Leaves.ToArray());
        CollectionAssert.AreEquivalent(reference.ExpandedPaths.Select(Normalize).ToArray(),actual.Modules.ToArray());
    }
    [TestMethod] public void AllFirstAndSecondEditsMatchIncludingUndo()
    {
        foreach(char first in "ABCDE")
        {
            var reference=new Reference();var actual=new FiveGraph();Compare(reference,actual);
            string p=first.ToString();reference.Expand("root/"+p);actual.Expand(p);Compare(reference,actual);
            foreach(string q in actual.Leaves.ToArray())
            {
                reference.Expand("root/"+q);actual.Expand(q);Compare(reference,actual);
                reference.Collapse("root/"+q);actual.Collapse(q);Compare(reference,actual);
            }
            reference.Collapse("root/"+p);actual.Collapse(p);Compare(reference,actual);
        }
    }
    [TestMethod] public void TwoFullRoundsThenContractEachRootBranch()
    {
        var reference=new Reference();var actual=new FiveGraph();
        for(int i=0;i<2;i++)foreach(string p in actual.Leaves.ToArray()){reference.Expand("root/"+p);actual.Expand(p);Compare(reference,actual);}
        foreach(char p in "ABCDE"){reference.Collapse("root/"+p);actual.Collapse(p.ToString());Compare(reference,actual);}
    }
}
