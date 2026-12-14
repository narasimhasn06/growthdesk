using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Shared.Data;

public sealed class ErrorLogEntry
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public string Service { get; set; } = "";
    public string Level { get; set; } = "";
    public string Message { get; set; } = "";
    public string? Exception { get; set; }
    public string? CorrelationId { get; set; }
    public string? SourceContext { get; set; }
}

public sealed class AuditEntry
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public string UserId { get; set; } = "";
    public string? UserEmail { get; set; }
    public string Action { get; set; } = "";      // View, Create, StatusChange, Login, LoginFailed, MfaEnabled...
    public string Entity { get; set; } = "";      // Contact, Lead, User
    public string EntityId { get; set; } = "";
    public string? Details { get; set; }
    public string? Ip { get; set; }
    public string? CorrelationId { get; set; }
    public string PrevHash { get; set; } = "";
    public string Hash { get; set; } = "";
}

public static class OpsModel
{
    public static void AddOpsTables(this ModelBuilder b)
    {
        b.Entity<ErrorLogEntry>(e =>
        {
            e.ToTable("error_log");
            e.HasIndex(x => x.At);
            e.Property(x => x.Service).HasMaxLength(40);
            e.Property(x => x.Level).HasMaxLength(20);
            e.Property(x => x.Message).HasMaxLength(4000);
            e.Property(x => x.CorrelationId).HasMaxLength(64);
        });
        b.Entity<AuditEntry>(e =>
        {
            e.ToTable("audit_log");
            e.HasIndex(x => x.At);
            e.HasIndex(x => new { x.Entity, x.EntityId });
            e.Property(x => x.Action).HasMaxLength(40);
            e.Property(x => x.Entity).HasMaxLength(40);
            e.Property(x => x.EntityId).HasMaxLength(64);
            e.Property(x => x.CorrelationId).HasMaxLength(64);
            e.Property(x => x.PrevHash).HasMaxLength(64);
            e.Property(x => x.Hash).HasMaxLength(64);
        });
    }
}