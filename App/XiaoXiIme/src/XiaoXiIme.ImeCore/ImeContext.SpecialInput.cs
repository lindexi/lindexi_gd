using XiaoXiIme.Dictionary;
using XiaoXiIme.Foundation;

namespace XiaoXiIme.ImeCore;

public sealed partial class ImeContext
{
    private readonly ISymbolDictionary? _symbolDictionary;
    private SpecialCandidates _displayedSpecial;

    private bool IsSpecialComposition => _reading.StartsWith('/');

    // Function candidates precede symbols. Only the displayed batch owns confirmation rights.
    private readonly record struct SpecialCandidates
    (
        IReadOnlyList<ImeCandidate> Items,
        ImeSpecialInputFunction? Function = null,
        int FunctionCount = 0
    );

    private ImeProcessResult ProcessSpecialInputDigit(int candidateIndex)
    {
        if ((uint)candidateIndex >= 10)
        {
            return new(Snapshot, null, true);
        }

        return InsertCharacter(candidateIndex == 9 ? '0' : (char)('1' + candidateIndex));
    }

    private SpecialCandidates QuerySpecialCandidates(string input, int maxCount)
    {
        var function = _options.SpecialInput.Find(input);
        var items = function?.QueryCandidates(maxCount) ?? [];
        if (items.Count >= maxCount)
        {
            return new(items.Count == maxCount ? items : items.Take(maxCount).ToArray(), function, maxCount);
        }

        var remaining = maxCount - items.Count;
        var symbols = _symbolDictionary?.QuerySymbols(input, remaining) ?? [];
        if (symbols.Count > remaining)
        {
            symbols = symbols.Take(remaining).ToArray();
        }

        if (items.Count == 0)
        {
            return new(symbols);
        }

        return new(symbols.Count == 0 ? items : [.. items, .. symbols], function, items.Count);
    }

    private ImeProcessResult ConfirmSpecialCandidate(int index)
    {
        var selected = _candidates[index];
        var function = index < _displayedSpecial.FunctionCount ? _displayedSpecial.Function : null;
        Clear();
        return function is null ? new(Snapshot, selected.Text, true) : function.Confirm(this, selected);
    }
}
