using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Http;

namespace GrowthDesk.Shared.Security;

/// Service-to-service calls (Day 6, ADR 0003): the CRM and Messaging services call each other's /internal/...
/// endpoints with a shared key in the X-Internal-Key header. The gateway has no route to /internal, so these
/// endpoints are reachable only inside the Docker network (or on localhost when run by hand).
public static class InternalKey
{
    public const string Header = "X-Internal-Key";
    public const string ConfigKey = "Internal:Key";
    public const int MinLength = 16;

    public static bool IsUsable(string? key) => key is not null && key.Length >= MinLength;

    /// True when the request carries the configured key. A missing or short configured key refuses every call.
    public static bool Matches(HttpRequest request, string? configured)
    {
        if (!IsUsable(configured)) return false;
        var given = request.Headers[Header].FirstOrDefault();
        if (string.IsNullOrEmpty(given)) return false;
        return CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(given), Encoding.UTF8.GetBytes(configured!));
    }

    public static IResult Refused() =>
        Results.Problem("This endpoint is for GrowthDesk services only.", statusCode: StatusCodes.Status401Unauthorized);
}
