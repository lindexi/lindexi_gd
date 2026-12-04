using System.Diagnostics;
using FFmpeg.AutoGen;

namespace FFmpeg.Core;

internal static class FFmpegNativeLibrary
{
    internal static string Initialize()
    {
        const string codec = "avcodec-61.dll";
        var directory = Path.Combine(AppContext.BaseDirectory, "ffmpeg");
        if (AppContext.GetData("NATIVE_DLL_SEARCH_DIRECTORIES") is string searchDirectories)
        {
            // The single-file host advertises its extraction directory in the native search path.
            foreach (var root in searchDirectories.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
            {
                var candidate = Path.Combine(root, "ffmpeg");
                if (!File.Exists(Path.Combine(candidate, codec))) continue;
                ffmpeg.RootPath = candidate;
                return string.Equals(Path.TrimEndingDirectorySeparator(root),
                    Path.TrimEndingDirectorySeparator(AppContext.BaseDirectory), StringComparison.OrdinalIgnoreCase)
                    ? "sidecar" : string.IsNullOrEmpty(typeof(FFmpegNativeLibrary).Assembly.Location)
                        ? "bundled-extraction" : "host-native-search";
            }
        }

        if (!File.Exists(Path.Combine(directory, codec)))
        {
            Trace.TraceError("FFmpeg native.resolve: reason=missing-library file={0} searched=host-native-search,sidecar", codec);
            throw new DllNotFoundException($"FFmpeg 7.1 x86 DLLs not found: {directory}");
        }
        ffmpeg.RootPath = directory;
        return "sidecar";
    }

    [Conditional("TRACE")]
    internal static void TraceVersion(string source)
    {
        string version;
        try { version = ffmpeg.av_version_info(); }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            Trace.TraceWarning("FFmpeg native.version: source={0} exception={1} hresult=0x{2:X8}", source, error.GetType().Name, error.HResult);
            return;
        }
        Trace.TraceInformation("FFmpeg native.version: source={0} version={1}", source, version);
    }
}
