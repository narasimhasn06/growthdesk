using System.Security.Cryptography;
using Microsoft.AspNetCore.DataProtection;

namespace GrowthDesk.Gateway.Auth;

public sealed class MfaTokens(IDataProtectionProvider provider)
{
    private readonly ITimeLimitedDataProtector _protector =
        provider.CreateProtector("GrowthDesk.MfaStep").ToTimeLimitedDataProtector();

    public string Create(string userId) => _protector.Protect(userId, TimeSpan.FromMinutes(5));

    public string? Read(string? token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        try { return _protector.Unprotect(token); }
        catch (CryptographicException) { return null; }   // expired or tampered
    }
}