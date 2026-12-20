using Microsoft.AspNetCore.Http.Features;
using Yarp.ReverseProxy.Forwarder;

internal sealed class RawTargetTransformer : HttpTransformer
{
    internal static readonly RawTargetTransformer Instance = new();

    private RawTargetTransformer() { }

    public override async ValueTask TransformRequestAsync(HttpContext httpContext, HttpRequestMessage proxyRequest,
        string destinationPrefix, CancellationToken cancellationToken)
    {
        await base.TransformRequestAsync(httpContext, proxyRequest, destinationPrefix, cancellationToken);

        // Kestrel's parsed path and System.Uri's default canonicalization can both change the original target.
        var rawTarget = httpContext.Features.Get<IHttpRequestFeature>()?.RawTarget;
        proxyRequest.RequestUri = new Uri(string.Concat(destinationPrefix, rawTarget), new UriCreationOptions
        {
            DangerousDisablePathAndQueryCanonicalization = true
        });
        proxyRequest.Headers.Host = null;
    }
}
