using System.Text.Json;
using XiaoXiIme.Dictionary;

namespace XiaoXiIme.Cli;

internal static class LocalDictionaryCommands
{
    internal static int ConvertSeWzc(DictionaryConvertSeWzcOptions options, TextWriter output, TextWriter error)
    {
        if (string.IsNullOrWhiteSpace(options.SourceDirectory) || string.IsNullOrWhiteSpace(options.TargetDirectory))
        {
            error.WriteLine("dictionary-convert-sewzc requires <source-directory> <target-directory>.");
            return 2;
        }

        try
        {
            SeWzcDictionarySourceConverter.Convert(options.SourceDirectory, options.TargetDirectory);
            output.WriteLine($"SeWZC dictionary snapshot converted: {Path.GetFullPath(options.TargetDirectory)}");
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException
                                              or InvalidOperationException or DictionarySourceException)
        {
            error.WriteLine(exception.Message);
            return 4;
        }
    }

    internal static int BuildPackages(DictionaryBuildPackagesOptions options, TextWriter output, TextWriter error)
    {
        if (string.IsNullOrWhiteSpace(options.SourceDirectory) || string.IsNullOrWhiteSpace(options.HostOutputDirectory))
        {
            error.WriteLine("dictionary-build-packages requires <source-directory> <host-output-directory>.");
            return 2;
        }

        try
        {
            DefaultDictionaryPackageBuilder.Build(options.SourceDirectory, options.HostOutputDirectory);
            var verificationError = IntegrationTestRunner.VerifyHostDictionaryPackages(options.HostOutputDirectory);
            if (verificationError is not null)
            {
                error.WriteLine(verificationError);
                return 4;
            }

            output.WriteLine($"Shared package: {DictionaryPackageLocations.GetDistributionPackageDirectory(options.HostOutputDirectory)}");
            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException
                                              or InvalidOperationException or DictionarySourceException or DictionaryPackageException)
        {
            error.WriteLine(exception.Message);
            return 4;
        }
    }

    internal static int Inspect(DictionaryInspectOptions options, TextWriter output, TextWriter error)
    {
        if (string.IsNullOrWhiteSpace(options.PackageDirectory))
        {
            error.WriteLine("dictionary-inspect requires <shared-directory>.");
            return 2;
        }

        try
        {
            var package = DictionaryPackageLoader.Inspect(options.PackageDirectory);
            if (options.Json)
            {
                output.WriteLine(JsonSerializer.Serialize(new
                {
                    packagePath = package.PackagePath,
                    packageKind = package.Manifest.PackageKind,
                    formatVersion = package.Manifest.FormatVersion,
                    compilerVersion = package.Manifest.CompilerVersion,
                    createdBy = package.Manifest.CreatedBy,
                    counts = package.Manifest.Counts,
                    shards = package.Manifest.Shards,
                    attribution = DictionaryAttribution.SourceName,
                    attributionNotice = DictionaryAttribution.Notice,
                    validation = "passed"
                }, new JsonSerializerOptions(JsonSerializerDefaults.Web) { WriteIndented = true }));
            }
            else
            {
                output.WriteLine($"Dictionary package: {package.PackagePath}");
                output.WriteLine($"Package kind: {package.Manifest.PackageKind}");
                output.WriteLine($"Format version: {package.Manifest.FormatVersion}");
                output.WriteLine($"Compiler version: {package.Manifest.CompilerVersion}");
                output.WriteLine($"Candidates: {package.Manifest.Counts.Candidates}");
                output.WriteLine($"Symbol inputs: {package.Manifest.Counts.SymbolInputs}");
                output.WriteLine($"Attribution: {DictionaryAttribution.SourceName}");
                output.WriteLine(DictionaryAttribution.Notice);
                output.WriteLine("Validation: passed");
            }

            return 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or ArgumentException or DictionaryPackageException)
        {
            error.WriteLine(exception.Message);
            return 4;
        }
    }
}
