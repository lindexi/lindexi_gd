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

    /// <summary>Returns the stable IPC spelling, independent of enum names.</summary>
    public static string ToWireName(this ImeAnchorSource source) => source switch
    {
        ImeAnchorSource.CandidatePosition => "candidate-position",
        ImeAnchorSource.CandidateExclude => "candidate-exclude",
        ImeAnchorSource.SystemCaret => "caret",
        ImeAnchorSource.QueryCharPosition => "query-char-position",
        ImeAnchorSource.AutomationCaret => "automation-caret",
        ImeAnchorSource.CompositionPosition => "composition-position",
        ImeAnchorSource.CompositionRegion => "composition-region",
        ImeAnchorSource.Cursor => "cursor",
        ImeAnchorSource.Window => "window",
        _ => "unavailable"
    };

    private static readonly Dictionary<string, ImeAnchorSource> Sources =
        Enum.GetValues<ImeAnchorSource>().ToDictionary(source => source.ToWireName(), StringComparer.Ordinal);

    internal static ImeAnchorSource FromWireName(string? name) =>
        name is null ? ImeAnchorSource.Unavailable : Sources.GetValueOrDefault(name);
}
