namespace XiaoXiIme.Dictionary;

public sealed record DictionaryPackageCounts
{
    public int Candidates { get; init; }

    public int SymbolInputs { get; init; }
}