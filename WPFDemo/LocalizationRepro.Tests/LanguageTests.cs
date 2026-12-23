using DotNetCampus.Localizations;
using Microsoft.VisualStudio.TestTools.UnitTesting;

[assembly: DoNotParallelize]

namespace LocalizationRepro.Tests;

[LocalizedConfiguration(Default = "zh-Hans", Current = "zh-Hans",
    EnsureKeysIdentical = true,
    GenerationMode = GenerationMode.Dictionary,
    DependencyMode = DependencyMode.Library,
    NotificationMode = NotificationMode.CurrentCulturePropertyChanged)]
public static partial class Lang;

[TestClass]
public class LanguageTests
{
    [TestMethod]
    public void WhenRootNotifiesThenNestedTitleUsesNewLanguage()
    {
        string titleDuringNotification = null;
        Lang.Current.PropertyChanged += (_, _) => titleDuringNotification = Lang.Current.App.Title;

        Lang.SetCurrent("en");

        Assert.AreEqual("Settings", (string)Lang.Current.App.Title);
        Assert.AreEqual("Settings", titleDuringNotification);
    }
}
