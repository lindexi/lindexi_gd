using System.Globalization;
using System.Runtime.InteropServices;
using ConnectionProxy.Core.Relay;
using ConnectionProxy.Server.Sessions;
using Microsoft.Extensions.Logging;

var defaultClientPort = TunnelConnections.DefaultClientPort.ToString(CultureInfo.InvariantCulture);
var defaultForwarderPort = TunnelConnections.DefaultForwarderPort.ToString(CultureInfo.InvariantCulture);
var clientPortText = args.Length == 2 ? args[0] : defaultClientPort;
var forwarderPortText = args.Length == 2 ? args[1] : defaultForwarderPort;

if (args.Length is not (0 or 2) || !TryPort(clientPortText, out var clientPort) ||
    !TryPort(forwarderPortText, out var forwarderPort) || clientPort == forwarderPort)
{
    Console.Error.WriteLine($"用法：ConnectionProxy.Server [<终端端口> <转发端口>]（默认 {defaultClientPort} {defaultForwarderPort}；两个端口应不同）");
    return 2;
}

using var stop = new CancellationTokenSource();
Console.CancelKeyPress += OnCancel;
using var signal = OperatingSystem.IsLinux() ? PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
{
    context.Cancel = true;
    stop.Cancel();
}) : null;
using var logs = LoggerFactory.Create(builder => builder.AddSimpleConsole());
var logger = logs.CreateLogger("ConnectionProxy.Server");
try
{
    await new TunnelServer(clientPort, forwarderPort, logger).RunAsync(stop.Token);
    return 0;
}
catch (IOException exception)
{
    StartupFailed(logger, clientPortText, forwarderPortText, exception);
    return 1;
}
finally
{
    Console.CancelKeyPress -= OnCancel;
}

void OnCancel(object? sender, ConsoleCancelEventArgs eventArgs)
{
    eventArgs.Cancel = true;
    stop.Cancel();
}

static bool TryPort(string text, out int port) => int.TryParse(text, out port) && port is >= 1 and <= 65535;

static void StartupFailed(ILogger logger, string clientPort, string forwarderPort, Exception exception) =>
    StartupFailureLog.Write(logger, clientPort, forwarderPort, exception);

internal static partial class StartupFailureLog
{
    [LoggerMessage(Level = LogLevel.Error, Message = "[Server][Listen] 无法启动监听。终端端口 {ClientPort}，转发端口 {ForwarderPort}。")]
    internal static partial void Write(ILogger logger, string clientPort, string forwarderPort, Exception exception);
}
