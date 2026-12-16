using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Intake;
using GrowthDesk.Crm.Api.Scoring;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record ContactRow(Guid Id, string Name, string? Email, string? Phone, string? Company, string Source,
    IReadOnlyList<string> Tags, int OpenLeads, DateTime CreatedAt, string? Temperature, bool OptedOut);
public sealed record ContactDetail(Guid Id, string FirstName, string LastName, string? Email, string? Phone, string? Company,
    string Source, IReadOnlyList<string> Tags, Guid? OwnerMemberId, DateTime CreatedAt, DateTime UpdatedAt,
    IReadOnlyList<LeadRow> Leads, string? TimeZone, bool OptedOut, DateOnly? Birthday = null);
/// Day 9: Birthday is optional (yyyy-mm-dd) and feeds the birthday journey.
public sealed record ContactBody(string? FirstName, string? LastName, string? Email, string? Phone, string? Company,
    string? Source, List<string>? Tags, DateOnly? Birthday = null);
public sealed record Page<T>(IReadOnlyList<T> Items, int Total, int PageNumber, int PageSize);
public sealed record TagCount(string Tag, int Contacts);

public static class ContactEndpoints
{
    public static void MapContactEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/contacts", List);
        w.MapGet("/contacts/{id:guid}", Get);
        w.MapPost("/contacts", Create);
        w.MapPut("/contacts/{id:guid}", Update);
        w.MapGet("/tags", Tags);
    }

    /// temperature: Hot, Warm or Cool (the contact's hottest open lead). optedOut=true: only people who opted out.
    private static async Task<IResult> List(CrmDb db, string? search, string? tag, string? temperature, bool? optedOut,
        int? page, int? pageSize, CancellationToken ct)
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
            var t = TagList.Clean(tag) ?? "";
            q = q.Where(c => c.Tags.Contains(t));
        }
        if (Enum.TryParse<Temperature>(temperature, true, out var band) && Enum.IsDefined(band))
        {
            // the contact's hottest open lead decides its band
            q = band switch
            {
                Temperature.Hot => q.Where(c => c.Leads.Any(l => l.Stage!.Kind == StageKind.Open && l.Temperature == Temperature.Hot)),
                Temperature.Warm => q.Where(c => c.Leads.Any(l => l.Stage!.Kind == StageKind.Open && l.Temperature == Temperature.Warm)
                    && !c.Leads.Any(l => l.Stage!.Kind == StageKind.Open && l.Temperature == Temperature.Hot)),
                _ => q.Where(c => c.Leads.Any(l => l.Stage!.Kind == StageKind.Open)
                    && c.Leads.Where(l => l.Stage!.Kind == StageKind.Open).All(l => l.Temperature == Temperature.Cool)),
            };
        }
        if (optedOut is { } o) q = q.Where(c => (c.OptedOutAt != null) == o);

        var total = await q.CountAsync(ct);
        var items = await q.OrderBy(c => c.LastName).ThenBy(c => c.FirstName).ThenBy(c => c.Id)
            .Skip((number - 1) * size).Take(size)
            .Select(c => new ContactRow(c.Id, c.FirstName + " " + c.LastName, c.Email, c.Phone, c.Company, c.Source, c.Tags,
                c.Leads.Count(l => l.Stage!.Kind == StageKind.Open), c.CreatedAt,
                c.Leads.Any(l => l.Stage!.Kind == StageKind.Open && l.Temperature == Temperature.Hot) ? "Hot"
                    : c.Leads.Any(l => l.Stage!.Kind == StageKind.Open && l.Temperature == Temperature.Warm) ? "Warm"
                    : c.Leads.Any(l => l.Stage!.Kind == StageKind.Open) ? "Cool" : null,
                c.OptedOutAt != null))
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
        if (Validate(req, access.DefaultCountry) is { } problem) return problem;
        if (await DuplicateAsync(db, access, req, null, ct) is { } duplicate) return duplicate;

        var now = clock.GetUtcNow().UtcDateTime;
        var c = new Contact { CreatedAt = now, OwnerMemberId = access.SeatMemberId ?? access.MemberId };
        Apply(c, req, access.DefaultCountry, now);
        db.Contacts.Add(c);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Create", "Contact", c.Id.ToString(), $"{access.AuditTag} source={c.Source}");
        return Results.Created($"/api/crm/w/{access.Slug}/contacts/{c.Id}", ToDetail(c, []));
    }

    private static async Task<IResult> Update(Guid id, ContactBody req, CrmDb db, WorkspaceAccess access, IAuditLog audit,
        TimeProvider clock, ScoringService scoring, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden("Your role in this workspace is read-only.");
        var c = await db.Contacts.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (c is null) return CrmResults.NotFound("Contact");
        // Day 10: a contact who only ever wrote on Telegram is reachable there, so it needs no email or phone
        if (Validate(req, access.DefaultCountry, c.TelegramChatId is not null) is { } problem) return problem;
        if (await DuplicateAsync(db, access, req, id, ct) is { } duplicate) return duplicate;

        Apply(c, req, access.DefaultCountry, clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "Contact", c.Id.ToString(), access.AuditTag);
        await scoring.RescoreContactAsync(id, ct);   // tags, email and phone feed the score
        var leads = await LeadEndpoints.Rows(db.Leads.AsNoTracking().Where(l => l.ContactId == id)
            .OrderByDescending(l => l.UpdatedAt)).ToListAsync(ct);
        return Results.Ok(ToDetail(c, leads));
    }

    private static ContactDetail ToDetail(Contact c, IReadOnlyList<LeadRow> leads) =>
        new(c.Id, c.FirstName, c.LastName, c.Email, c.Phone, c.Company, c.Source, c.Tags, c.OwnerMemberId,
            c.CreatedAt, c.UpdatedAt, leads, c.TimeZone, c.OptedOutAt is not null, c.Birthday);

    private static IResult? Validate(ContactBody req, string country, bool hasTelegram = false)
    {
        var problems = new Dictionary<string, string[]>();
        if (string.IsNullOrWhiteSpace(req.FirstName) || req.FirstName.Trim().Length > 80) problems["firstName"] = ["Enter a first name of up to 80 characters."];
        if ((req.LastName?.Trim().Length ?? 0) > 80) problems["lastName"] = ["Use up to 80 characters."];
        var email = CleanEmail(req.Email);
        if (email is not null && !WorkspaceEndpoints.IsEmail(email)) problems["email"] = ["Enter a valid email address."];
        var phone = req.Phone?.Trim();
        if (!string.IsNullOrEmpty(phone) && PhoneNumbers.Normalize(phone, country) is null)
            problems["phone"] = [country.Length > 0
                ? $"Enter a phone number for {country}, or start it with + and the country code."
                : "Start the phone number with + and the country code."];
        if (email is null && string.IsNullOrEmpty(phone) && !hasTelegram) problems["email"] = ["Give an email or a phone number."];
        if ((req.Company?.Trim().Length ?? 0) > 120) problems["company"] = ["Use up to 120 characters."];
        if ((req.Source?.Trim().Length ?? 0) > 40) problems["source"] = ["Use up to 40 characters."];
        if (req.Birthday is { } b && (b.Year < 1900 || b > DateOnly.FromDateTime(DateTime.UtcNow)))
            problems["birthday"] = ["Enter a birthday in the past, after 1900."];
        if (req.Tags is { } tags && (tags.Count > TagList.Max || tags.Any(t => TagList.Clean(t) is null || t.Trim().Length > 60)))
            problems["tags"] = [$"Up to {TagList.Max} tags of letters and numbers, up to 30 characters each."];
        return problems.Count > 0 ? Results.ValidationProblem(problems) : null;
    }

    private static void Apply(Contact c, ContactBody req, string country, DateTime now)
    {
        c.FirstName = req.FirstName!.Trim();
        c.LastName = req.LastName?.Trim() ?? "";
        c.Email = CleanEmail(req.Email);
        c.Phone = PhoneNumbers.Normalize(req.Phone, country);   // E.164; Validate has already refused one it can't read
        c.Company = string.IsNullOrWhiteSpace(req.Company) ? null : req.Company.Trim();
        c.Source = string.IsNullOrWhiteSpace(req.Source) ? "Manual" : req.Source.Trim();
        c.Tags = TagList.Merge(req.Tags);
        c.Birthday = req.Birthday;
        c.UpdatedAt = now;
    }

    private static string? CleanEmail(string? email) =>
        string.IsNullOrWhiteSpace(email) ? null : email.Trim().ToLowerInvariant();

    // Checks the whole workspace, not only what a seat can see, so a seat can't create a second copy of a
    // contact that belongs to someone else. Email and phone are compared normalised: "07700 900101" and
    // "+44 7700 900101" are the same number. The answer carries the contact's id only if the caller may open it.
    private static async Task<IResult?> DuplicateAsync(CrmDb db, WorkspaceAccess access, ContactBody req, Guid? except, CancellationToken ct)
    {
        var email = CleanEmail(req.Email);
        var phone = PhoneNumbers.Normalize(req.Phone, access.DefaultCountry);
        if (email is null && phone is null) return null;
        var match = await db.Contacts.IgnoreQueryFilters()
            .Where(c => c.WorkspaceId == access.WorkspaceId && c.Id != except
                && ((email != null && c.Email == email) || (phone != null && c.Phone == phone)))
            .OrderByDescending(c => email != null && c.Email == email)
            .Select(c => new { c.Id, SameEmail = email != null && c.Email == email })
            .FirstOrDefaultAsync(ct);
        if (match is null) return null;
        var visible = await db.Contacts.AnyAsync(c => c.Id == match.Id, ct);
        var what = match.SameEmail ? "email" : "phone number";
        return Results.Problem($"A contact with that {what} already exists in this workspace.",
            statusCode: StatusCodes.Status409Conflict,
            extensions: visible ? new Dictionary<string, object?> { ["contactId"] = match.Id } : null);
    }

    /// Every tag in use, with how many contacts carry it (as far as the caller can see), most used first.
    private static async Task<IResult> Tags(CrmDb db, CancellationToken ct)
    {
        var lists = await db.Contacts.AsNoTracking().Select(c => c.Tags).Take(20_000).ToListAsync(ct);
        return Results.Ok(lists.SelectMany(t => t).GroupBy(t => t)
            .Select(g => new TagCount(g.Key, g.Count()))
            .OrderByDescending(t => t.Contacts).ThenBy(t => t.Tag).ToList());
    }

    private static string Escape(string s) => s.Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
}
