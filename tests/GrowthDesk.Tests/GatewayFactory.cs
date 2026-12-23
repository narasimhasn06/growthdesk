using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc.Testing;

namespace GrowthDesk.Tests;

public sealed class GatewayFactory : WebApplicationFactory<Program>
{
    public const string Password = "Test-Password-123!";
    public const string SigningKey = "test-only-signing-key-at-least-32-bytes-long!";
    public const string ServiceKey = "gateway-only-service-key";

    // Day 24: stands in for the Python agents service and answers with the headers it was sent
    private readonly WebApplication _agents = StartAgentsStub();

    public GatewayFactory()
    {
        // environment variables are read when the gateway builds its configuration
        Environment.SetEnvironmentVariable("Jwt__SigningKey", SigningKey);
        Environment.SetEnvironmentVariable("Seed__DefaultPassword", Password);
        Environment.SetEnvironmentVariable("Internal__Key", ServiceKey);
        Environment.SetEnvironmentVariable("ReverseProxy__Clusters__agents__Destinations__d1__Address", _agents.Urls.First() + "/");
        Environment.SetEnvironmentVariable("ConnectionStrings__Identity",
            Environment.GetEnvironmentVariable("TEST_DB")
            ?? throw new InvalidOperationException("Set TEST_DB to a Postgres connection string for growthdesk_test."));
    }

    private static WebApplication StartAgentsStub()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");      // any free port
        var app = builder.Build();
        app.Run(ctx => ctx.Response.WriteAsJsonAsync(new
        {
            path = ctx.Request.Path.Value,
            headers = ctx.Request.Headers.ToDictionary(h => h.Key.ToLowerInvariant(), h => h.Value.ToString()),
        }));
        app.StartAsync().GetAwaiter().GetResult();
        return app;
    }

    public override async ValueTask DisposeAsync()
    {
        await _agents.DisposeAsync();
        await base.DisposeAsync();
    }
}