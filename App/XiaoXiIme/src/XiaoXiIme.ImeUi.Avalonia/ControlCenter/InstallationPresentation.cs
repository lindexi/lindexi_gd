namespace XiaoXiIme.ImeUi.Avalonia;

internal sealed class InstallationPresentation
{
    private InstallationPresentation(string title, string hint)
    {
        Title = title;
        Hint = hint;
    }

    public string Title { get; }
    public string Hint { get; }
    private InstallationStatus? Status { get; init; }
    public bool Installed => Status == InstallationStatus.Installed;
    public bool Missing => Status == InstallationStatus.Missing;
    public bool Broken => Status == InstallationStatus.Broken;
    public bool Unknown => Status == InstallationStatus.Unknown;
    public bool Checking { get; private init; }
    public bool Installing { get; private init; }
    public bool Success { get; private init; }
    public bool Failure { get; private init; }
    public bool Busy => Checking || Installing;
    public bool ShowSettingsAction => Installed || Success;
    public bool ShowReinstall => Installed || Broken;
    public bool ShowRepair => ShowReinstall || Unknown;

    internal static InstallationPresentation Detecting => new(LocalizedText.Current.ControlCenter.Checking,
        LocalizedText.Current.ControlCenter.CheckingHint) { Checking = true };

    internal static InstallationPresentation InProgress => new(LocalizedText.Current.ControlCenter.Installing,
        LocalizedText.Current.ControlCenter.InstallingHint) { Installing = true };

    internal static InstallationPresentation Result(bool succeeded) => succeeded
        ? new(LocalizedText.Current.ControlCenter.Success, LocalizedText.Current.ControlCenter.SuccessHint) { Success = true }
        : new(LocalizedText.Current.ControlCenter.Failure, LocalizedText.Current.ControlCenter.FailureHint) { Failure = true };

    internal static InstallationPresentation From(InstallationStatus status) => status switch
    {
        InstallationStatus.Installed => new(LocalizedText.Current.ControlCenter.Installed,
            LocalizedText.Current.ControlCenter.InstalledHint) { Status = status },
        InstallationStatus.Missing => new(LocalizedText.Current.ControlCenter.Missing,
            LocalizedText.Current.ControlCenter.MissingHint) { Status = status },
        InstallationStatus.Broken => new(LocalizedText.Current.ControlCenter.Broken,
            LocalizedText.Current.ControlCenter.BrokenHint) { Status = status },
        _ => new(LocalizedText.Current.ControlCenter.Unknown,
            LocalizedText.Current.ControlCenter.UnknownHint) { Status = InstallationStatus.Unknown }
    };
}
