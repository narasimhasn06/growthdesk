using GrowthDesk.Shared.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Data;

/// <summary>CRM data. Day 1: only the shared error_log and audit_log tables.
/// Day 3 adds workspaces, members, contacts, leads, pipelines and stages.</summary>
public sealed class CrmDb(DbContextOptions<CrmDb> options) : DbContext(options)
{
    protected override void OnModelCreating(ModelBuilder b)
    {
        b.HasDefaultSchema("crm");
        b.AddOpsTables();
    }
}
