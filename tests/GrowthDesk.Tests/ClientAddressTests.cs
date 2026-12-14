using System.Net;
using GrowthDesk.Gateway.Auth;
using Microsoft.AspNetCore.Http;

namespace GrowthDesk.Tests;

/// <summary>Values taken from the Day 17 live log check (Render + Cloudflare + Vercel).</summary>
public sealed class ClientAddressTests
{
    private static DefaultHttpContext Request(string remote, params (string Name, string Value)[] headers)
    {
        var ctx = new DefaultHttpContext();
        ctx.Connection.RemoteIpAddress = IPAddress.Parse(remote);
        foreach (var (name, value) in headers) ctx.Request.Headers[name] = value;
        return ctx;
    }

    [Fact]
    public void Through_Vercel_the_Vercel_header_is_the_visitor_even_with_a_forged_forwarded_for() =>
        Assert.Equal("49.206.18.73", ClientAddress.For(Request("172.68.174.135",
            ("X-Forwarded-For", "1.2.3.4,13.201.57.154"),
            ("X-Vercel-Forwarded-For", "49.206.18.73"),
            ("CF-Connecting-IP", "13.201.57.154")), behindProxy: true));

    [Fact]
    public void Through_Vercel_rotating_servers_still_count_as_one_visitor() =>
        Assert.Equal(
            ClientAddress.For(Request("172.68.175.125", ("X-Vercel-Forwarded-For", "49.206.18.73"), ("CF-Connecting-IP", "13.234.136.243")), true),
            ClientAddress.For(Request("172.68.175.119", ("X-Vercel-Forwarded-For", "49.206.18.73"), ("CF-Connecting-IP", "3.109.132.52")), true));

    [Fact]
    public void Straight_to_Render_the_Cloudflare_header_is_the_visitor() =>
        Assert.Equal("49.206.18.73", ClientAddress.For(Request("172.68.174.74",
            ("X-Forwarded-For", "1.2.3.4"),
            ("CF-Connecting-IP", "49.206.18.73")), behindProxy: true));

    [Fact]
    public void Without_proxies_the_headers_are_ignored() =>
        Assert.Equal("127.0.0.1", ClientAddress.For(Request("127.0.0.1",
            ("X-Vercel-Forwarded-For", "5.6.7.8"), ("CF-Connecting-IP", "5.6.7.8")), behindProxy: false));

    [Fact]
    public void Behind_proxies_without_the_headers_the_connection_is_used() =>
        Assert.Equal("10.0.0.5", ClientAddress.For(Request("10.0.0.5"), behindProxy: true));
}
