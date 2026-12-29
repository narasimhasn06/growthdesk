using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Serilog;
using Serilog.Events;

namespace GrowthDesk.Shared.Logging;

public static class LoggingSetup
{
    public static WebApplicationBuilder AddGrowthDeskLogging<TDb>(this WebApplicationBuilder builder, string service)
        where TDb : DbContext
    {
        builder.Services.AddSerilog((services, log) => log
            .MinimumLevel.Information()
            .MinimumLevel.Override("Microsoft.AspNetCore", LogEventLevel.Warning)
            .MinimumLevel.Override("Microsoft.EntityFrameworkCore", LogEventLevel.Warning)
            .MinimumLevel.Override("Yarp", LogEventLevel.Warning)
            // Day 32: the HTTP client logs each address it calls, and Telegram's addresses hold the bot's token
            .MinimumLevel.Override("System.Net.Http.HttpClient", LogEventLevel.Warning)
            .Enrich.FromLogContext()
            .Enrich.WithProperty("Service", service)
            .WriteTo.Console(outputTemplate:
                "[{Timestamp:HH:mm:ss} {Level:u3}] {Service} {CorrelationId} {Message:lj}{NewLine}{Exception}")
            .WriteTo.Sink(new DbErrorSink<TDb>(services, service)));
        return builder;
    }
}