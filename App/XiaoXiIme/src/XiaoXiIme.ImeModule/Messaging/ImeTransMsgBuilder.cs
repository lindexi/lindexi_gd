using XiaoXiIme.ImeInterop;

namespace XiaoXiIme.ImeModule;

public static class ImeTransMsgBuilder
{
    private const uint PreeditFlags = ImeConstants.GcsCompStr | ImeConstants.GcsCompAttr | ImeConstants.GcsCompClause
        | ImeConstants.GcsCompReadStr | ImeConstants.GcsCompReadAttr | ImeConstants.GcsCompReadClause
        | ImeConstants.GcsCursorPos | ImeConstants.GcsDeltaStart;
    private const uint ResultFlags = ImeConstants.GcsResultStr | ImeConstants.GcsResultClause;

    public static TransMsg[] BuildMessages(ImeToAsciiResult result) => BuildMessages(result, wasComposing: false);

    internal static TransMsg[] BuildMessages
        (ImeToAsciiResult result, bool wasComposing, bool includeLegacyFlags = true)
    {
        ArgumentNullException.ThrowIfNull(result);

        if (!result.Handled)
        {
            return [];
        }

        if (result.CommitText is { Length: > 0 } commit && result.Snapshot.IsComposing)
        {
            var update = new TransMsg
            {
                Message = ImeConstants.WmImeComposition,
                WParam = commit[0],
                LParam = (nint)(ResultFlags | PreeditFlags),
            };
            return wasComposing
                ? [update]
                : [new TransMsg { Message = ImeConstants.WmImeStartComposition }, update];
        }

        if (!string.IsNullOrEmpty(result.CommitText))
        {
            var update = new TransMsg
            {
                Message = ImeConstants.WmImeComposition,
                WParam = result.CommitText[0],
                LParam = (nint)ResultFlags,
            };
            var end = new TransMsg { Message = ImeConstants.WmImeEndComposition };
            // Some clients only consume result strings inside an active composition, even without preedit.
            return wasComposing
                ? [update, end]
                : [new TransMsg { Message = ImeConstants.WmImeStartComposition }, update, end];
        }

        if (result.Snapshot.IsComposing)
        {
            TransMsg[] messages =
            [
                new TransMsg
                {
                    Message = ImeConstants.WmImeStartComposition,
                },
                new TransMsg
                {
                    Message = ImeConstants.WmImeComposition,
                    LParam = (nint)PreeditFlags,
                },
            ];
            return wasComposing ? messages[1..] : messages;
        }

        if (!wasComposing)
        {
            return [];
        }

        // Inline clients need the empty composition update to remove preedit; END alone does not clear it.
        return includeLegacyFlags
            ? [new TransMsg { Message = ImeConstants.WmImeEndComposition }]
            :
            [
                new TransMsg { Message = ImeConstants.WmImeComposition },
                new TransMsg { Message = ImeConstants.WmImeEndComposition },
            ];
    }
}