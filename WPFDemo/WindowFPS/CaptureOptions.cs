using System.Globalization;

namespace WindowFPS;

internal sealed record CaptureOptions(nint? Window, TimeSpan Duration, string OutputPath)
{
    internal static CaptureOptions? Parse(string[] args)
    {
        nint? window = null;
        var foreground = false;
        TimeSpan? duration = null;
        string? outputPath = null;

        for (var i = 0; i < args.Length; i++)
        {
            switch (args[i])
            {
                case "--foreground" when !foreground && window is null:
                    foreground = true;
                    break;
                case "--hwnd" when !foreground && window is null && i + 1 < args.Length:
                    if (!TryParseHandle(args[++i], out var handle))
                    {
                        return null;
                    }
                    window = handle;
                    break;
                case "--duration" when duration is null && i + 1 < args.Length:
                    if (!double.TryParse(args[++i], NumberStyles.Float, CultureInfo.InvariantCulture, out var seconds) ||
                        !(seconds >= 0.001 && seconds <= 86400))
                    {
                        return null;
                    }
                    duration = TimeSpan.FromSeconds(seconds);
                    break;
                case "--output" when outputPath is null && i + 1 < args.Length:
                    var path = args[++i];
                    if (string.IsNullOrWhiteSpace(path) || path.StartsWith("--", StringComparison.Ordinal))
                    {
                        return null;
                    }
                    outputPath = path;
                    break;
                default:
                    return null;
            }
        }

        return (foreground || window.HasValue) && duration.HasValue && outputPath is not null
            ? new CaptureOptions(window, duration.Value, outputPath)
            : null;
    }

    private static bool TryParseHandle(string value, out nint handle)
    {
        var hex = value.StartsWith("0x", StringComparison.OrdinalIgnoreCase);
        var digits = hex ? value.AsSpan(2) : value.AsSpan();
        if (nuint.TryParse(digits, hex ? NumberStyles.AllowHexSpecifier : NumberStyles.None,
                CultureInfo.InvariantCulture, out var number) && number != 0)
        {
            handle = unchecked((nint)number);
            return true;
        }

        handle = 0;
        return false;
    }
}
