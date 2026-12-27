using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Gateway.Connect;

/// Day 30 (ADR 0013): a user let Claude into one workspace. It lasts 90 days at most, and ends at once on Disconnect.
public sealed class McpConnection
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public string UserId { get; set; } = "";
    public string Workspace { get; set; } = "";        // the slug; the CRM checks the membership on every call
    public bool CanWrite { get; set; }
    public string ClientId { get; set; } = "";
    public string ClientName { get; set; } = "";       // "Claude" or "Claude Code"
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? LastUsedAt { get; set; }          // to the minute
    public DateTime? RevokedAt { get; set; }
}

public enum McpTokenKind { Code, Access, Refresh }

/// A sign-in code (5 minutes), an access token (1 hour) or a refresh token (30 days). Only the hash is kept.
public sealed class McpToken
{
    public Guid Id { get; set; } = Guid.CreateVersion7();
    public Guid ConnectionId { get; set; }
    public McpTokenKind Kind { get; set; }
    public string TokenHash { get; set; } = "";
    public string? RedirectUri { get; set; }           // of a code: the exchange must name the same one
    public string? CodeChallenge { get; set; }         // of a code: PKCE, S256
    public DateTime CreatedAt { get; set; }
    public DateTime ExpiresAt { get; set; }
    public DateTime? UsedAt { get; set; }              // codes and refresh tokens work once
}

public static class ConnectModel
{
    public static void AddConnectTables(this ModelBuilder b)
    {
        b.Entity<McpConnection>(e =>
        {
            e.ToTable("mcp_connections");
            e.HasIndex(x => x.UserId);
            e.Property(x => x.Workspace).HasMaxLength(60);
            e.Property(x => x.ClientId).HasMaxLength(300);
            e.Property(x => x.ClientName).HasMaxLength(40);
        });
        b.Entity<McpToken>(e =>
        {
            e.ToTable("mcp_tokens");
            e.HasIndex(x => x.TokenHash).IsUnique();
            e.HasIndex(x => x.ConnectionId);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(10);
            e.Property(x => x.TokenHash).HasMaxLength(64);
            e.Property(x => x.RedirectUri).HasMaxLength(200);
            e.Property(x => x.CodeChallenge).HasMaxLength(64);
            e.HasOne<McpConnection>().WithMany().HasForeignKey(x => x.ConnectionId).OnDelete(DeleteBehavior.Cascade);
        });
    }
}
