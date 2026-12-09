using System.Runtime.CompilerServices;
using XiaoXiIme.ImeModule;

namespace XiaoXiIme.ImeModule.Tests;

[CollectionDefinition("Lifecycle environment", DisableParallelization = true)]
public class LifecycleEnvironmentCollection
{
}

[Collection("Lifecycle environment")]
public class ImeLifecycleDiagnosticsTests
{
    [Fact]
    public async Task NotifyIme_WhenCompositionNotificationArrivesThenWritesDefaultFocusLogAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }

        const uint index = 0x840EF6A2;
        ImeExports.NotifyImeManaged(0, XiaoXiIme.ImeInterop.ImeConstants.NiCompositionStr, index, 0);

        var directory = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "XiaoXiIme", "Logs");
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        while (true)
        {
            if (Directory.Exists(directory))
            {
                foreach (var path in Directory.EnumerateFiles(directory, $"ime-focus-{Environment.ProcessId}-*.log"))
                {
                    using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
                    using var reader = new StreamReader(stream);
                    var text = await reader.ReadToEndAsync(timeout.Token);
                    if (text.Contains("stage=composition-notify-result himc=0x0 index=0x840EF6A2 handled=False", StringComparison.Ordinal))
                    {
                        return;
                    }
                }
            }
            if (timeout.IsCancellationRequested)
            {
                Assert.Fail("The default focus log did not record the composition notification result.");
            }
            await Task.Delay(25);
        }
    }

    [Theory]
    [InlineData(null, 0)]
    [InlineData(null, 1)]
    [InlineData("", 0)]
    [InlineData("   ", 1)]
    [InlineData("C:\\invalid|ime-log.txt", 0)]
    [InlineData("C:\\invalid|ime-log.txt", 1)]
    public unsafe void ImeSetActiveContext_WhenLogDisabledOrInvalidThenSucceeds(string? path, int active)
    {
        var previous = Environment.GetEnvironmentVariable("XIAOXIIME_LIFECYCLE_LOG");
        try
        {
            Environment.SetEnvironmentVariable("XIAOXIIME_LIFECYCLE_LOG", path);
            delegate* unmanaged[Stdcall]<nint, int, int> export = &ImeExports.ImeSetActiveContext;

            Assert.Equal(1, export(0, active));
        }
        finally
        {
            Environment.SetEnvironmentVariable("XIAOXIIME_LIFECYCLE_LOG", previous);
        }
    }

    [Fact]
    public unsafe void ImeSetActiveContext_WhenLogPathIsADirectoryThenSucceeds()
    {
        var directory = Directory.CreateTempSubdirectory("XiaoXiIme-log-");
        const string variable = "XIAOXIIME_LIFECYCLE_LOG";
        var previous = Environment.GetEnvironmentVariable(variable);
        try
        {
            Environment.SetEnvironmentVariable(variable, directory.FullName);
            delegate* unmanaged[Stdcall]<nint, int, int> export = &ImeExports.ImeSetActiveContext;

            Assert.Equal(1, export(0, 1));
        }
        finally
        {
            Environment.SetEnvironmentVariable(variable, previous);
            directory.Delete();
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("C:\\invalid|ime-log.txt")]
    public unsafe void ImeSelect_WhenLogDisabledOrInvalidThenSucceeds(string? path)
    {
        var previous = Environment.GetEnvironmentVariable("XIAOXIIME_LIFECYCLE_LOG");
        try
        {
            Environment.SetEnvironmentVariable("XIAOXIIME_LIFECYCLE_LOG", path);
            delegate* unmanaged[Stdcall]<nint, int, int> export = &ImeExports.ImeSelect;

            Assert.Equal(1, export(0, 1));
        }
        finally
        {
            Environment.SetEnvironmentVariable("XIAOXIIME_LIFECYCLE_LOG", previous);
        }
    }
}