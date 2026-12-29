using System.Text.Json.Serialization;

namespace XiaoXiIme.Foundation;

public readonly record struct ImeInputTargetIdentity(
    ImeSessionId SessionId, long WindowHandle, uint ProcessId, uint ThreadId,
    string? WindowIdentityProperty, long WindowIdentity);

public readonly record struct ImeAnchorPosition(
    ImeAnchorSource Source, int ClientX, int ClientY, int ScreenX, int ScreenY,
    int ExcludeTop, int? ClientExcludeTop, ImeAnchorRectangle? ClientExclusion, uint Dpi);

/// <summary>Immutable target snapshot; screen coordinates are physical pixels, client coordinates are target-window units.</summary>
public sealed record ImeCandidateAnchor
(
    ImeSessionId SessionId,
    long WindowHandle,
    uint ProcessId,
    uint ThreadId,
    int ClientX,
    int ClientY,
    int ScreenX,
    int ScreenY,
    int ExcludeTop,
    uint Dpi,
    string Source,
    bool IsValid,
    string? Failure = null,
    int? ClientExcludeTop = null,
    string? WindowIdentityProperty = null,
    long WindowIdentity = 0,
    long ObservationSequence = 0,
    ImeAnchorRectangle? ClientExclusion = null,
    ImeAnchorRectangle? ClientCompositionRegion = null,
    long CompositionStartSequence = 0
)
{
    [JsonIgnore]
    public ImeInputTargetIdentity Target => new(SessionId, WindowHandle, ProcessId, ThreadId, WindowIdentityProperty, WindowIdentity);

    [JsonIgnore]
    public ImeAnchorSource Kind => ImeAnchorSources.FromWireName(Source);

    [JsonIgnore]
    public ImeAnchorQuality Quality => IsValid ? Kind.GetQuality() : ImeAnchorQuality.Unavailable;

    [JsonIgnore]
    public ImeAnchorPosition? Position => Quality <= ImeAnchorQuality.Fallback ? null :
        new(Kind, ClientX, ClientY, ScreenX, ScreenY, ExcludeTop, ClientExcludeTop,
            Kind == ImeAnchorSource.CandidateExclude ? ClientExclusion : null, Dpi);

    // Older senders stored the composition layout region in the exclusion field.
    [JsonIgnore]
    public ImeAnchorRectangle? ReferenceRegion => ClientCompositionRegion ??
        (Kind == ImeAnchorSource.CompositionRegion ? ClientExclusion : null);
}