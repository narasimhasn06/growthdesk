using GrowthDesk.Shared.Logging;
using GrowthDesk.Shared.Security;
using Yarp.ReverseProxy.Transforms;
using Yarp.ReverseProxy.Transforms.Builder;

namespace GrowthDesk.Gateway.Proxy;

/// Day 24 (ADR 0007): what the gateway sends to the Python agents service. On the live site that service has its own
/// public address, so it answers only calls that carry the shared internal key, and the gateway is the one that adds it.
/// The headers sent on are a short list, not a copy: no cookies, no visitor address, nothing Vercel or Cloudflare added.
public static class AgentsForwarding
{
    public const string ClusterId = "agents";
    private static readonly string[] Forwarded = ["Authorization", "Accept", Correlation.Header, "MCP-Protocol-Version", "Mcp-Method", "Mcp-Name"];

    public static void Apply(TransformBuilderContext context, string? internalKey)
    {
        if (context.Route.ClusterId != ClusterId) return;
        context.CopyRequestHeaders = false;
        context.UseDefaultForwarders = false;
        context.AddRequestTransform(t =>
        {
            var from = t.HttpContext.Request;
            foreach (var name in Forwarded)
            {
                var value = from.Headers[name].ToString();
                if (value.Length > 0) t.ProxyRequest.Headers.TryAddWithoutValidation(name, value);
            }
            if (from.ContentType is { Length: > 0 } type)
                t.ProxyRequest.Content?.Headers.TryAddWithoutValidation("Content-Type", type);
            // Always the gateway's own key: one the caller sent was never copied
            if (InternalKey.IsUsable(internalKey))
                t.ProxyRequest.Headers.TryAddWithoutValidation(InternalKey.Header, internalKey);
            return default;
        });
    }
}
