using Yarp.ReverseProxy.Forwarder;

internal static partial class RelayLog
{
    [LoggerMessage(1, LogLevel.Critical, "[ApiRelay][Startup] Relay:Destination must be an HTTP(S) origin. Destination={Destination}")]
    internal static partial void InvalidDestination(ILogger logger, string? destination);

    [LoggerMessage(2, LogLevel.Information, "[ApiRelay][Startup] Forwarding configured. Destination={Destination}")]
    internal static partial void Configured(ILogger logger, string? destination);

    [LoggerMessage(3, LogLevel.Debug, "[ApiRelay][Forward] Sending request. RequestId={RequestId} Method={Method} Path={Path} Destination={Destination}")]
    internal static partial void Forwarding(ILogger logger, string requestId, string method, string? path, string? destination);

    [LoggerMessage(4, LogLevel.Information, "[ApiRelay][Forward] Request finished. RequestId={RequestId} Method={Method} Path={Path} StatusCode={StatusCode} ElapsedMs={ElapsedMs:F2}")]
    internal static partial void Completed(ILogger logger, string requestId, string method, string? path, int statusCode, double elapsedMs);

    [LoggerMessage(5, LogLevel.Warning, "[ApiRelay][Forward] Forwarding failed. RequestId={RequestId} Method={Method} Path={Path} Destination={Destination} ForwarderError={ForwarderError} StatusCode={StatusCode} ResponseStarted={ResponseStarted} ElapsedMs={ElapsedMs:F2}")]
    internal static partial void Failed(ILogger logger, string requestId, string method, string? path, string? destination,
        ForwarderError forwarderError, int statusCode, bool responseStarted, double elapsedMs, Exception? exception);

    [LoggerMessage(6, LogLevel.Warning, "[ApiRelay][Forward] Request target must be in origin-form. RequestId={RequestId} Method={Method} Path={Path}")]
    internal static partial void UnsupportedTarget(ILogger logger, string requestId, string method, string? path);
}
