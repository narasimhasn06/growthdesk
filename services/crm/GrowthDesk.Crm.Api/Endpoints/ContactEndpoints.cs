using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record ContactRow(Guid Id, string Name, string? Email, string? Phone, string? Company, string Source,
    IReadOnlyList<string> Tags, int OpenLeads, DateTime CreatedAt);
public sealed record ContactDetail(Guid Id, string FirstName, string LastName, string? Email, string? Phone, string? Company,
    string Source, IReadOnlyList<string> Tags, Guid? OwnerMemberId, DateTime CreatedAt, DateTime UpdatedAt,
    IReadOnlyList<LeadRow> Leads);
public sealed record ContactBody(string? FirstName, string? LastName, string? Email, string? Phone, string? Company,
    string? Source, List<string>? Tags);
public sealed record Page<T>(IReadOnlyList<T> Items, int Total, int PageNumber, int PageSize);

public static class ContactEndpoints
{
    public static void MapContactEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/contacts", List);
        w.MapGet("/contacts/{id:guid}", Get);
        w.MapPost("/contacts", Create);
        w.MapPut("/contacts/{id:guid}", Update);
    }

    private static async Task<IResult> List(CrmDb db, string? search, string? tag, int? page, int? pageSize, CancellationToken ct)
    {
        var size = Math.Clamp(pageSize ?? 25, 1, 100);
        var number = Math.Max(page ?? 1, 1);
        var q = db.Contacts.AsNoTracking();
        if (!string.IsNullOrWhiteSpace(search))
        {
            var pattern = $"%{Escape(search.Trim())}%";
            q = q.Where(c => EF.Functions.ILike(c.FirstName + " " + c.LastName, pattern, "\\")
                || (c.Email != null && EF.Functions.ILike(c.Email, pattern, "\\"))
                || (c.Phone != null && EF.Functions.ILike(c.Phone, pattern, "\\"))
                || (c.Company != null && EF.Functions.ILike(c.Company, pattern, "\\")));
        }
        if (!string.IsNullOrWhiteSpace(tag))
        {
            var t = tag.Trim().ToLowerInvariant();
            q = q.Where(c => c.Tags.Contains(t));
        }

        var total = await q.CountAsync(ct);
        var items = await q.OrderBy(c => c.LastName).ThenBy(c => c.FirstName).ThenBy(c => c.Id)
            .Skip((number - 1) * size).Take(size)
            .Select(c => new ContactRow(c.Id, c.FirstName + " " + c.LastName, c.Email, c.Phone, c.Company, c.Source, c.Tags,
                c.Leads.Count(l => l.Stage!.Kind == StageKind.Open), c.CreatedAt))
            .ToListAsync(ct);
        return Results.Ok(new Page<ContactRow>(items, total, number, size));
    }

    private static async Task<IResult> Get(Guid id, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        var c = await db.Contacts.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return CrmResults.NotFound("Contact");
        var leads = await LeadEndpoints.Rows(db.Leads.AsNoTracking().Where(l => l.ContactId == id)
            .OrderByDescending(l => l.UpdatedAt)).ToListAsync(ct);
        await audit.WriteAsync("View", "Contact", c.Id.ToString(), access.AuditTag);   // contact details are personal data
        return Results.Ok(ToDetail(c, leads));
    }

    private static async Task<IResult> Create(ContactBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        if (Validate(req) is { } problem) return problem;
        var email = CleanEmail(req.Email);
        if (email is not null && await EmailTakenAsync(db, access, email, null, ct))
            return CrmResults.Conflict("A contact with that email already exists in this workspace.");

        var now = clock.GetUtcNow().UtcDateTime;
        var c = new Contact { CreatedAt = now, OwnerMemberId = access.SeatMemberId ?? access.MemberId };
        Apply(c, req, now);
        db.Contacts.Add(c);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Create", "Contact", c.Id.ToString(), $"{access.AuditTag} source={c.Source}");
        return Results.Created($"/api/crm/w/{access.Slug}/contacts/{c.Id}", ToDetail(c, []));
    }

    private static async Task<IResult> Update(Guid id, ContactBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        if (Validate(req) is { } problem) return problem;
        var c = await db.Contacts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return CrmResults.NotFound("Contact");
        var email = CleanEmail(req.Email);
        if (email is not null && await EmailTakenAsync(db, access, email, id, ct))
            return CrmResults.Conflict("Another contact in this workspace has that email.");

        Apply(c, req, clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Contact", c.Id.ToString(), access.AuditTag);
        var leads = await LeadEndpoints.Rows(db.Leads.AsNoTracking().Where(l => l.ContactId == id)
            .OrderByDescending(l => l.UpdatedAt)).ToListAsync(ct);
        return Results.Ok(ToDetail(c, leads));
    }

    private static ContactDetail ToDetail(Contact c, IReadOnlyList<LeadRow> leads) =>
        new(c.Id, c.FirstName, c.LastName, c.Email, c.Phone, c.Company, c.Source, c.Tags, c.OwnerMemberId,
            c.CreatedAt, c.UpdatedAt, leads);

    private static IResult? Validate(ContactBody req)
    {
        var problems = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(req.FirstName) || req.FirstName.Trim().Length > 80) problems["firstName"] = ["Enter a first name of up to 80 characters."];
        if ((req.LastName?.Trim().Length ?? 0) > 80) problems["lastName"] = ["Use up to 80 characters."];
        var email = CleanEmail(req.Email);
        if (email is not null && !WorkspaceEndpoints.IsEmail(email)) problems["email"] = ["Enter a valid email address."];
        var phone = req.Phone?.Trim();
        if (!string.IsNullOrEmpty(phone) && (phone.Length > 32 || phone.Count(char.IsDigit) < 7 || phone.Any(ch => !(char.IsDigit(ch) || " +-().".Contains(ch)))))
            problems["phone"] = ["Enter a phone number: digits, spaces, + - ( ) only."];
        if (email is null && string.IsNullOrEmpty(phone)) problems["email"] = ["Give an email or a phone number."];
        if ((req.Company?.Trim().Length ?? 0) > 120) problems["company"] = ["Use up to 120 characters."];
        if ((req.Source?.Trim().Length ?? 0) > 40) problems["source"] = ["Use up to 40 characters."];
        if (req.Tags is { } tags && (tags.Count > 10 || tags.Any(t => string.IsNullOrWhiteSpace(t) || t.Trim().Length > 30)))
            problems["tags"] = ["Up to 10 tags of up to 30 characters each."];
        return problems.Count > 0 ? Results.ValidationProblem(problems) : null;
    }

    private static void Apply(Contact c, ContactBody req, DateTime now)
    {
        c.FirstName = req.FirstName!.Trim();
        c.LastName = req.LastName?.Trim() ?? "";
        c.Email = CleanEmail(req.Email);
        c.Phone = string.IsNullOrWhiteSpace(req.Phone) ? null : req.Phone.Trim();
        c.Company = string.IsNullOrWhiteSpace(req.Company) ? null : req.Company.Trim();
        c.Source = string.IsNullOrWhiteSpace(req.Source) ? "Manual" : req.Source.Trim();
        c.Tags = (req.Tags ?? []).Select(t => t.Trim().ToLowerInvariant()).Distinct().ToList();
        c.UpdatedAt = now;
    }

    private static string? CleanEmail(string? email) =>
        string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();

    // Checks the whole workspace, not only what a seat can see, so a seat can't create a second copy
    // of a contact that belongs to someone else. Day 4 turns this into proper de-duplication.
    private static Task<bool> EmailTakenAsync(CrmDb db, WorkspaceAccess access, string email, Guid? except, CancellationToken ct) =>
        db.Contacts.IgnoreQueryFilters()
            .AnyAsync(c => c.WorkspaceId == access.WorkspaceId && c.Email == email && c.Id != except, ct);

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
