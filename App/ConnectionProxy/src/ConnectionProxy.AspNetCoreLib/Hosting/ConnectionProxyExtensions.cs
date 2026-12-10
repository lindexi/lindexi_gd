using ConnectionProxy.Core.Forwarding;
using ConnectionProxy.Core.Relay;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ConnectionProxy.AspNetCoreLib.Hosting;

/// <summary>Registers the tunnel forwarder in an ASP.NET Core host.</summary>
public static class ConnectionProxyExtensions
{
    /// <summary>Uses the tunnel server's default forwarder port and the specified local HTTP port.</summary>
    public static IServiceCollection AddConnectionProxy(this IServiceCollection services, string serverHost, int localPort) =>
        services.AddConnectionProxy(serverHost, TunnelConnections.DefaultForwarderPort, localPort);

    /// <summary>Forwards tunnel data to the app's existing loopback HTTP listener after startup.</summary>
    public static IServiceCollection AddConnectionProxy(this IServiceCollection services, string serverHost, int serverPort, int localPort)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(serverHost);
        ArgumentOutOfRangeException.ThrowIfLessThan(serverPort, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(serverPort, 65535);
        ArgumentOutOfRangeException.ThrowIfLessThan(localPort, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(localPort, 65535);
        services.AddHostedService(services => new ForwardingService(
            new LoopbackForwarder(serverHost, serverPort, localPort, services.GetRequiredService<ILogger<ForwardingService>>()),
            services.GetRequiredService<IHostApplicationLifetime>()));
        return services;
    }

    private sealed class ForwardingService(LoopbackForwarder forwarder, IHostApplicationLifetime lifetime) : BackgroundService
    {
        protected override async Task ExecuteAsync(CancellationToken stoppingToken)
        {
            var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            using var registration = lifetime.ApplicationStarted.Register(() => started.TrySetResult());
            try
            {
                await started.Task.WaitAsync(stoppingToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                return;
            }

            await forwarder.RunAsync(stoppingToken).ConfigureAwait(false);
        }
    }
}
