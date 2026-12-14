using GrowthDesk.Shared.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Data;

/// CRM data. Row-level tenancy (ADR 0001, decision 4): every workspace-owned table carries WorkspaceId,
/// a query filter limits reads to the current workspace (and a seat to its own leads and contacts),
/// and SaveChanges refuses writes that cross workspaces.
public sealed class CrmDb(DbContextOptions<CrmDb> options, WorkspaceAccess access) : DbContext(options)
{
    public DbSet<Workspace> Workspaces => Set<Workspace>();
    public DbSet<WorkspaceMember> Members => Set<WorkspaceMember>();
    public DbSet<Pipeline> Pipelines => Set<Pipeline>();
    public DbSet<Stage> Stages => Set<Stage>();
    public DbSet<Contact> Contacts => Set<Contact>();
    public DbSet<Lead> Leads => Set<Lead>();
    public DbSet<LeadStageChange> StageChanges => Set<LeadStageChange>();

    // Read by the query filters at query time (EF parameterises DbContext properties).
    public Guid CurrentWorkspaceId => access.WorkspaceId;
    public Guid? CurrentSeatMemberId => access.SeatMemberId;

    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasDefaultSchema("crm");
        b.AddOpsTables();

        b.Entity<Workspace>(e =>
        {
            e.ToTable("workspaces");
            e.HasIndex(x => x.Slug).IsUnique();
            e.Property(x => x.Slug).HasMaxLength(40);
            e.Property(x => x.Name).HasMaxLength(120);
            e.Property(x => x.Industry).HasMaxLength(200);
            e.Property(x => x.TimeZone).HasMaxLength(64);
            e.Property(x => x.Currency).HasMaxLength(3);
        });

        b.Entity<WorkspaceMember>(e =>
        {
            e.ToTable("workspace_members");
            e.HasIndex(x => new { x.WorkspaceId, x.Email }).IsUnique();
            e.HasIndex(x => x.UserId);
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.UserId).HasMaxLength(64);
            e.Property(x => x.DisplayName).HasMaxLength(120);
            e.Property(x => x.Role).HasConversion<string>().HasMaxLength(20);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<Pipeline>(e =>
        {
            e.ToTable("pipelines");
            e.HasIndex(x => x.WorkspaceId);
            e.Property(x => x.Name).HasMaxLength(80);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Stages).WithOne().HasForeignKey(s => s.PipelineId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<Stage>(e =>
        {
            e.ToTable("stages");
            e.HasIndex(x => new { x.PipelineId, x.Position });
            e.Property(x => x.Name).HasMaxLength(80);
            e.Property(x => x.Kind).HasConversion<string>().HasMaxLength(10);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });

        b.Entity<Contact>(e =>
        {
            e.ToTable("contacts");
            e.HasIndex(x => new { x.WorkspaceId, x.Email });
            e.HasIndex(x => new { x.WorkspaceId, x.Phone });
            e.Property(x => x.FirstName).HasMaxLength(80);
            e.Property(x => x.LastName).HasMaxLength(80);
            e.Property(x => x.Email).HasMaxLength(256);
            e.Property(x => x.Phone).HasMaxLength(32);
            e.Property(x => x.Company).HasMaxLength(120);
            e.Property(x => x.Source).HasMaxLength(40);
            e.HasOne<Workspace>().WithMany().HasForeignKey(x => x.WorkspaceId).OnDelete(DeleteBehavior.Restrict);
            e.HasMany(x => x.Leads).WithOne(l => l.Contact).HasForeignKey(l => l.ContactId).OnDelete(DeleteBehavior.Restrict);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId
                && (CurrentSeatMemberId == null
                    || x.OwnerMemberId == CurrentSeatMemberId
                    || x.Leads.Any(l => l.AssignedMemberId == CurrentSeatMemberId)));
        });

        b.Entity<Lead>(e =>
        {
            e.ToTable("leads");
            e.HasIndex(x => new { x.WorkspaceId, x.StageId });
            e.HasIndex(x => new { x.WorkspaceId, x.AssignedMemberId });
            e.Property(x => x.Title).HasMaxLength(160);
            e.Property(x => x.Source).HasMaxLength(40);
            e.Property(x => x.Value).HasPrecision(14, 2);
            e.HasOne(x => x.Stage).WithMany().HasForeignKey(x => x.StageId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Pipeline>().WithMany().HasForeignKey(x => x.PipelineId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne(x => x.AssignedMember).WithMany().HasForeignKey(x => x.AssignedMemberId).OnDelete(DeleteBehavior.SetNull);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId
                && (CurrentSeatMemberId == null || x.AssignedMemberId == CurrentSeatMemberId));
        });

        b.Entity<LeadStageChange>(e =>
        {
            e.ToTable("lead_stage_changes");
            e.HasIndex(x => new { x.LeadId, x.At });
            e.Property(x => x.By).HasMaxLength(256);
            e.HasOne<Lead>().WithMany().HasForeignKey(x => x.LeadId).OnDelete(DeleteBehavior.Cascade);
            e.HasQueryFilter(x => x.WorkspaceId == CurrentWorkspaceId);
        });
    }

    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        GuardWorkspace();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        GuardWorkspace();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    /// A new workspace-owned row gets the current workspace; any write to another workspace's row,
    /// or any move of a row to another workspace, throws. Last line of defence behind the endpoints.
    private void GuardWorkspace()
    {
        foreach (var entry in ChangeTracker.Entries<IWorkspaceOwned>())
        {
            if (entry.State is EntityState.Unchanged or EntityState.Detached) continue;
            if (!access.IsSet)
                throw new InvalidOperationException("No workspace is selected, so workspace data cannot be saved.");
            if (entry.State == EntityState.Added && entry.Entity.WorkspaceId == Guid.Empty)
                entry.Entity.WorkspaceId = access.WorkspaceId;
            if (entry.Entity.WorkspaceId != access.WorkspaceId
                || (entry.State == EntityState.Modified && entry.Property(nameof(IWorkspaceOwned.WorkspaceId)).IsModified))
                throw new InvalidOperationException(
                    $"Refused to save {entry.Entity.GetType().Name}: it belongs to another workspace.");
        }
    }
}
