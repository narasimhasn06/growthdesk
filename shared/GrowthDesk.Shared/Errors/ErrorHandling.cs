using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Shared.Errors;

public static class ErrorHandling
{
    public static IServiceCollection AddGrowthDeskErrors(this IServiceCollection services)
    {
        // In Development, minimal APIs throw on unreadable JSON, which became a 500. Answer 400 instead.
        services.Configure<RouteHandlerOptions>(o => o.ThrowOnBadRequest = false);
        services.AddProblemDetails(o => o.CustomizeProblemDetails = ctx =>
        {
            ctx.ProblemDetails.Extensions.Remove("exception");     // never send stack traces
            ctx.ProblemDetails.Extensions["correlationId"] = ctx.HttpContext.TraceIdentifier;
        });
        return services;
    }

    // Exceptions become a 500 ProblemDetails; empty 4xx/5xx responses get a ProblemDetails body too.
    public static IApplicationBuilder UseGrowthDeskErrors(this IApplicationBuilder app) =>
        app.UseExceptionHandler().UseStatusCodePages();
}