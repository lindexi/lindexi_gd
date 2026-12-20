using System.Diagnostics;
using System.Net;
using Microsoft.AspNetCore.Http.Features;
using Yarp.ReverseProxy.Forwarder;

var builder = WebApplication.CreateSlimBuilder(args);
builder.WebHost.PreferHostingUrls(false);
builder.WebHost.ConfigureKestrel(options =>
{
    // Keep the listener fixed even if deployment configuration defines additional Kestrel endpoints.
    options.Configure(new ConfigurationBuilder().Build(), reloadOnChange: false);
    options.Listen(IPAddress.Loopback, 5690);
});
builder.Logging.AddSimpleConsole(options => options.SingleLine = true);
builder.Services.AddHttpForwarder();

var destination = builder.Configuration["Relay:Destination"];
if (!Uri.TryCreate(destination, UriKind.Absolute, out var upstream) ||
    upstream.Scheme is not ("http" or "https") || upstream.Host.Length == 0 ||
    upstream.AbsolutePath != "/" || upstream.Query.Length != 0 ||
    upstream.Fragment.Length != 0 || upstream.UserInfo.Length != 0)
{
    using var loggerFactory = LoggerFactory.Create(logging => logging.AddSimpleConsole());
    RelayLog.InvalidDestination(loggerFactory.CreateLogger("ApiRelay"), destination);
    return 1;
}

builder.Services.AddSingleton(_ => new HttpMessageInvoker(new SocketsHttpHandler
{
    AllowAutoRedirect = false,
    UseCookies = false,
    UseProxy = false,
    ConnectTimeout = TimeSpan.FromSeconds(15),
    PooledConnectionLifetime = TimeSpan.FromMinutes(5)
}));

await using var app = builder.Build();
var forwarder = app.Services.GetRequiredService<IHttpForwarder>();
var client = app.Services.GetRequiredService<HttpMessageInvoker>();
var origin = upstream.GetLeftPart(UriPartial.Authority);
var options = new ForwarderRequestConfig { AllowResponseBuffering = false };
var logger = app.Logger;

app.Run(async context =>
{
    var started = Stopwatch.GetTimestamp();
    var requestId = context.TraceIdentifier;
    var method = context.Request.Method;
    var path = context.Request.Path.Value;
    var rawTarget = context.Features.Get<IHttpRequestFeature>()?.RawTarget;
    if (string.IsNullOrEmpty(rawTarget) || rawTarget[0] != '/')
    {
        context.Response.StatusCode = StatusCodes.Status400BadRequest;
        RelayLog.UnsupportedTarget(logger, requestId, method, path);
        return;
    }

    RelayLog.Forwarding(logger, requestId, method, path, destination);
    var error = await forwarder.SendAsync(context, origin, client, options, RawTargetTransformer.Instance);
    var elapsed = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
    if (error == ForwarderError.None)
    {
        RelayLog.Completed(logger, requestId, method, path, context.Response.StatusCode, elapsed);
        return;
    }

    // YARP sets the failure status or aborts the response if its headers have already been sent.
    RelayLog.Failed(logger, requestId, method, path, destination, error,
        context.Response.StatusCode, context.Response.HasStarted, elapsed,
        context.GetForwarderErrorFeature()?.Exception);
});

RelayLog.Configured(logger, destination);
await app.RunAsync();
return 0;
