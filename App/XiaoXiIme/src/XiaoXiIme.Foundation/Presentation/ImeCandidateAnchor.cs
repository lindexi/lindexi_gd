using System.Text.Json.Serialization;

namespace XiaoXiIme.Foundation;

public readonly record struct ImeInputTargetIdentity(
    ImeSessionId SessionId, long WindowHandle, uint ProcessId, uint ThreadId,
    string? WindowIdentityProperty = null, long WindowIdentity = 0);

/// <summary>Coordinates are in target-window client units.</summary>
public sealed record ImeAnchorPosition(
    ImeAnchorSource Source, int ClientX, int ClientY, int ClientExcludeTop, uint Dpi,
    ImeAnchorRectangle? ClientExclusion = null);

public sealed record ImeCandidateAnchor(
    ImeInputTargetIdentity Target,
    long ObservationSequence,
    ImeAnchorPosition? Position,
    ImeAnchorRectangle? ReferenceRegion = null,
    long CompositionStartSequence = 0)
{
    [JsonIgnore]
    public ImeAnchorQuality Quality => Position?.Source.GetQuality() ?? ImeAnchorQuality.Unavailable;
}
