using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using GrowthDesk.Shared.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace GrowthDesk.Shared.Audit;

public interface IAuditLog
{
    Task WriteAsync(string action, string entity, string entityId, string? details = null,
        string? userId = null, string? userEmail = null);
}

public sealed class AuditLog<TDb>(TDb db, IHttpContextAccessor http, TimeProvider clock) : IAuditLog
    where TDb : DbContext
{
    private const long LockKey = 5_202_612;   // any fixed number, shared by every audit write

    public async Task WriteAsync(string action, string entity, string entityId, string? details = null,
        string? userId = null, string? userEmail = null)
    {
        var ctx = http.HttpContext;
        var now = clock.GetUtcNow().UtcDateTime;
        var entry = new AuditEntry
        {
            At = new DateTime(now.Ticks - now.Ticks % 10, DateTimeKind.Utc),   // microseconds, as Postgres stores them
            UserId = userId ?? ctx?.User.FindFirstValue("sub") ?? "anonymous",
            UserEmail = userEmail ?? ctx?.User.FindFirstValue("email"),
            Action = action,
            Entity = entity,
            EntityId = entityId,
            Details = details,
            Ip = ctx?.Request.Headers["X-Forwarded-For"].FirstOrDefault()?.Split(',')[0].Trim()
                 ?? ctx?.Connection.RemoteIpAddress?.ToString(),
            CorrelationId = ctx?.TraceIdentifier
        };

        // Call this AFTER your own SaveChanges: it saves anything still pending on the same DbContext.
        var providerName = db.Database.ProviderName ?? "";
        var isMySql = providerName.Contains("MySql", StringComparison.OrdinalIgnoreCase);

        // MySQL's GET_LOCK belongs to the connection, not the transaction. Hold one connection open until
        // RELEASE_LOCK, so the lock can't outlive the work or be released on a different connection.
        if (isMySql) await db.Database.OpenConnectionAsync();
        try
        {
            await using var tx = await db.Database.BeginTransactionAsync();
            if (providerName == "Microsoft.EntityFrameworkCore.SqlServer")
                await db.Database.ExecuteSqlRawAsync(
                    "EXEC sp_getapplock @Resource = N'growthdesk-audit', @LockMode = N'Exclusive', @LockOwner = N'Transaction'");
            else if (isMySql)
            {
                var got = (await db.Database
                    .SqlQueryRaw<long?>("SELECT CAST(GET_LOCK('growthdesk-audit', 10) AS SIGNED) AS Value")
                    .ToListAsync()).Single();
                if (got != 1) throw new InvalidOperationException("Could not take the audit lock within 10 seconds.");
            }
            else
                await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock({LockKey})");

            entry.PrevHash = await db.Set<AuditEntry>().OrderByDescending(a => a.Id)
                .Select(a => a.Hash).FirstOrDefaultAsync() ?? "GENESIS";
            entry.Hash = AuditChain.ComputeHash(entry);
            db.Set<AuditEntry>().Add(entry);
            await db.SaveChangesAsync();
            await tx.CommitAsync();
        }
        finally
        {
            if (isMySql)
            {
                await db.Database.ExecuteSqlRawAsync("DO RELEASE_LOCK('growthdesk-audit')");
                await db.Database.CloseConnectionAsync();
            }
        }
    }
}

public static class AuditChain
{
    public static string ComputeHash(AuditEntry e) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
        $"{e.PrevHash}|{e.At:O}|{e.UserId}|{e.UserEmail}|{e.Action}|{e.Entity}|{e.EntityId}|{e.Details}|{e.Ip}|{e.CorrelationId}")));

    public static async Task<(bool Ok, int Checked, long? BrokenAtId)> VerifyAsync(DbContext db)
    {
        var prev = "GENESIS";
        var count = 0;
        await foreach (var e in db.Set<AuditEntry>().AsNoTracking().OrderBy(a => a.Id).AsAsyncEnumerable())
        {
            count++;
            if (e.PrevHash != prev || e.Hash != ComputeHash(e)) return (false, count, e.Id);
            prev = e.Hash;
        }
        return (true, count, null);
    }
}

public static class AuditSetup
{
    public static IServiceCollection AddGrowthDeskAudit<TDb>(this IServiceCollection services) where TDb : DbContext
    {
        services.AddHttpContextAccessor();
        services.TryAddSingleton(TimeProvider.System);
        services.AddScoped<IAuditLog, AuditLog<TDb>>();
        return services;
    }
}