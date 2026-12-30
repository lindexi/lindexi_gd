namespace XiaoXiIme.Foundation;

public enum ImeAnchorSource
{
    Unavailable,
    CandidatePosition,
    CandidateExclude,
    SystemCaret,
    QueryCharPosition,
    AutomationCaret,
    CompositionPosition,
    CompositionRegion,
    Cursor,
    Window
}

/// <summary>Ordered by reliability, independently of the cost of querying a source.</summary>
public enum ImeAnchorQuality
{
    Unavailable,
    Fallback,
    Composition,
    Text,
    Explicit
}

public static class ImeAnchorSources
{
    /// <summary>Classifies a source for comparison with an existing composition start.</summary>
    public static ImeAnchorQuality GetQuality(this ImeAnchorSource source) => source switch
    {
        ImeAnchorSource.CandidatePosition or ImeAnchorSource.CandidateExclude => ImeAnchorQuality.Explicit,
        ImeAnchorSource.SystemCaret or ImeAnchorSource.QueryCharPosition or ImeAnchorSource.AutomationCaret => ImeAnchorQuality.Text,
        ImeAnchorSource.CompositionPosition => ImeAnchorQuality.Composition,
        ImeAnchorSource.CompositionRegion or ImeAnchorSource.Cursor or ImeAnchorSource.Window => ImeAnchorQuality.Fallback,
        _ => ImeAnchorQuality.Unavailable
    };
}
