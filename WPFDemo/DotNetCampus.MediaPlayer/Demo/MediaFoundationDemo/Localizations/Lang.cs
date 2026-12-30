using DotNetCampus.Localizations;

namespace MediaPlayerDemo;

[LocalizedConfiguration(Default = "zh-Hans", EnsureKeysIdentical = true, NotificationMode = NotificationMode.InitOnly)]
internal static partial class Lang;
