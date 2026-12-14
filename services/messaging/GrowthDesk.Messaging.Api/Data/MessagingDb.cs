using GrowthDesk.Shared.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Messaging.Api.Data;

public sealed class AlertSettings
{
    public int Id { get; set; } = 1;                  // always one row
    public bool Enabled { get; set; } = true;         // master switch for every alert email
    public bool ErrorAlerts { get; set; } = true;
    public int ThrottleMinutes { get; set; } = 15;    // at most one email per error type in this time
    public bool QueueAlerts { get; set; } = true;     // used from Day 8 for the AI approval queue
    public int QueueMaxItems { get; set; } = 5;
    public int QueueMaxHours { get; set; } = 24;
}

public sealed class AlertRecipient
{
    public int Id { get; set; }
    public string Email { get; set; } = "";
    public bool Enabled { get; set; } = true;
    public string AddedBy { get; set; } = "";
    public DateTime AddedAt { get; set; }
}

public sealed class AlertHistory
{
    public long Id { get; set; }
    public DateTime At { get; set; }
    public string Kind { get; set; } = "";            // Error, Test (ApprovalQueue from Day 8)
    public string Key { get; set; } = "";             // what the throttle compares
    public string Subject { get; set; } = "";
    public int Recipients { get; set; }
    public string Result { get; set; } = "";          // Sent, Failed, No recipients
}

public sealed class ScanState
{
    public string Source { get; set; } = "";          // which service's error_log
    public long LastId { get; set; }                  // last row already looked at
}

public sealed record RecipientDto(int Id, string Email, bool Enabled, string AddedBy, DateTime AddedAt);

public sealed class MessagingDb(DbContextOptions<MessagingDb> options) : DbContext(options)
{
    public DbSet<AlertSettings> Settings => Set<AlertSettings>();
    public DbSet<AlertRecipient> Recipients => Set<AlertRecipient>();
    public DbSet<AlertHistory> History => Set<AlertHistory>();
    public DbSet<ScanState> ScanStates => Set<ScanState>();

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasDefaultSchema("messaging");
        b.AddOpsTables();

        b.Entity<AlertSettings>(e =>
        {
            e.ToTable("alert_settings");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasData(new AlertSettings());
        });
        b.Entity<AlertRecipient>(e =>
        {
            e.ToTable("alert_recipients");
            e.Property(x => x.Email).HasMaxLength(254);
            e.HasIndex(x => x.Email).IsUnique();
            e.Property(x => x.AddedBy).HasMaxLength(254);
        });
        b.Entity<AlertHistory>(e =>
        {
            e.ToTable("alert_history");
            e.Property(x => x.Kind).HasMaxLength(20);
            e.Property(x => x.Key).HasMaxLength(200);
            e.Property(x => x.Subject).HasMaxLength(200);
            e.Property(x => x.Result).HasMaxLength(30);
            e.HasIndex(x => new { x.Kind, x.Key, x.At });
        });
        b.Entity<ScanState>(e =>
        {
            e.ToTable("scan_state");
            e.HasKey(x => x.Source);
            e.Property(x => x.Source).HasMaxLength(40);
        });
    }
}
