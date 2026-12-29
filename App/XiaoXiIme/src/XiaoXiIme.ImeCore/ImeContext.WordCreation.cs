using XiaoXiIme.Dictionary;
using XiaoXiIme.Foundation;

namespace XiaoXiIme.ImeCore;

public sealed partial class ImeContext
{
    // Each selection keeps its previous draft, so settings changes can share a draft without sharing edits.
    private sealed record WordDraft(string Text, string Reading, string Input, WordDraft? Previous)
    {
        internal static readonly WordDraft Empty = new("", "", "", null);

        internal WordDraft? Append(ImeCandidate candidate, string input)
        {
            if (string.IsNullOrWhiteSpace(candidate.Reading) ||
                Text.Length + candidate.Text.Length > PhoneticDictionarySourceParser.MaxTextLength)
            {
                return null;
            }

            var reading = Join(Reading, candidate.Reading);
            return reading.Length > PhoneticDictionarySourceParser.MaxReadingLength
                ? null : new(Text + candidate.Text, reading, input, this);
        }

        internal CompositionText Display(string input, int caret) => new(input, Text + input, Text.Length + caret)
        {
            ModeLabel = WordCreationFunction.Title,
            ConfirmedText = Text
        };
    }

    private WordDraft? _draft;
    private WordDraft? ReadyWord => _reading.Length == 0 && _draft?.Previous is not null ? _draft : null;

    /// <summary>Indicates whether the current composition is collecting a word.</summary>
    public bool IsCreatingWord => _draft is not null;

    internal ImeProcessResult BeginWordCreation()
    {
        _draft = WordDraft.Empty;
        return new(Snapshot, null, true);
    }

    /// <summary>Handles a key with durable registration for completed words.</summary>
    public ValueTask<ImeProcessResult> ProcessKeyAsync(ImeKey key, ISpecialWordStore store, CancellationToken token)
    {
        ArgumentNullException.ThrowIfNull(store);
        return key.Kind == ImeKeyKind.Enter && ReadyWord is { } draft
            ? SaveDraftAsync(draft, store, token) : new(ProcessKey(key));
    }

    private async ValueTask<ImeProcessResult> SaveDraftAsync(WordDraft draft, ISpecialWordStore store, CancellationToken token)
    {
        var saved = await store.RegisterAsync(new(draft.Text, draft.Reading, 1), token).ConfigureAwait(false);
        return FinishDraft(draft, saved);
    }

    private ImeProcessResult FinishDraft(WordDraft draft, bool saved)
    {
        if (!saved || !ReferenceEquals(_draft, draft) || _reading.Length != 0)
        {
            return new(Snapshot, null, true);
        }

        Clear();
        return new(Snapshot, draft.Text, true);
    }

    private ImeProcessResult? EditWord(WordDraft draft, ImeKey key)
    {
        switch (key.Kind)
        {
            case ImeKeyKind.Enter:
                return FinishDraft(draft, ReadyWord is not null && RegisterWord(draft.Reading, draft.Text));
            case ImeKeyKind.Backspace when _reading.Length == 0:
                if (draft.Previous is not null)
                {
                    _draft = draft.Previous;
                    _reading = draft.Input;
                    _caretIndex = _reading.Length;
                    _selection = 0;
                    RefreshCandidates();
                }
                return new(Snapshot, null, true);
            case ImeKeyKind.Character when !IsCandidatePageCharacter(key.Character) &&
                !char.IsAsciiDigit(key.Character) && !CanInsertCharacter(key.Character):
                return new(Snapshot, null, true);
            case ImeKeyKind.Character when char.IsAsciiDigit(key.Character) && _candidates.Count == 0:
                return new(Snapshot, null, true);
            default:
                return null;
        }
    }
}
