using FluentValidation;
using Microsoft.AspNetCore.Http;

namespace GrowthDesk.Shared.Validation;

public sealed class ValidationFilter<T>(IValidator<T> validator) : IEndpointFilter where T : class
{
    public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
    {
        if (ctx.Arguments.OfType<T>().FirstOrDefault() is not { } body)
            return TypedResults.Problem("The request body is missing.", statusCode: StatusCodes.Status400BadRequest);
        var result = await validator.ValidateAsync(body);
        return result.IsValid ? await next(ctx) : TypedResults.ValidationProblem(result.ToDictionary());
    }
}