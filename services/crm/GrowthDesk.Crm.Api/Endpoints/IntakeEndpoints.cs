using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Intake;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record IntakeSourceDto(Guid Id, string Kind, string Name, string KeyPrefix, Guid? PipelineId, string? PipelineName,
    IReadOnlyList<string> Tags, bool Active, DateTime CreatedAt, DateTime? LastReceivedAt, int ReceivedCount, string HookPath);
public sealed record NewIntakeSource(string? Kind, string? Name, Guid? PipelineId, List<string>? Tags);
public sealed record IntakeSourceUpdate(string? Name, Guid? PipelineId, List<string>? Tags, bool Active);
public sealed record IntakeSourceWithKey(IntakeSourceDto Source, string Key);
public sealed record IntakeEventRow(long Id, DateTime ReceivedAt, string Channel, string? SourceName, string Outcome, string? Reason,
    Guid? ContactId, string? ContactName, Guid? LeadId, string? LeadTitle, string? AssignedName, string Summary);
public sealed record HookResponse(IReadOnlyList<IntakeResult> Results);
public sealed record ImportRowResult(int Row, string Outcome, string? Reason, Guid? ContactId, Guid? LeadId, string? AssignedTo);
public sealed record ImportResponse(bool DryRun, IReadOnlyList<string> MappedColumns, IReadOnlyList<string> IgnoredColumns,
    IReadOnlyList<ImportPreviewRow> Preview, IReadOnlyList<ImportRowResult> Results);

/// Lead intake (Day 4). Managers set up sources, each with its own secret key, and read the intake log.
/// Outside systems post to /api/hooks/{ws} with the key; the gateway lets that one path through without a sign-in.
public static class IntakeEndpoints
{
    private const int MaxHookBytes = 64 * 1024;
    private const int MaxCsvBytes = 1024 * 1024;
    public const string KeyHeader = "X-GrowthDesk-Key";

    public static void MapIntakeEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/intake/sources", ListSources);
        w.MapPost("/intake/sources", CreateSource);
        w.MapPut("/intake/sources/{id:guid}", UpdateSource);
        w.MapPost("/intake/sources/{id:guid}/rotate-key", RotateKey);
        w.MapPost("/intake/sources/{id:guid}/sample", SendSample);
        w.MapGet("/intake/events", ListEvents);
        w.MapPost("/import/contacts", ImportContacts);
    }

    /// The public webhook. No sign-in: the source key is the credential, sent as the X-GrowthDesk-Key header
    /// or, for senders that can't set headers, as ?key=. GET answers Meta's subscription check.
    public static void MapHookEndpoints(this WebApplication app)
    {
        app.MapPost("/api/hooks/{ws}", Receive).AllowAnonymous();
        app.MapGet("/api/hooks/{ws}", VerifyMeta).AllowAnonymous();
    }

    // ---- sources ----

    private static async Task<IResult> ListSources(CrmDb db, WorkspaceAccess access, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can see intake sources.");
        var pipelines = await db.Pipelines.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        var sources = await db.IntakeSources.AsNoTracking().OrderBy(s => s.CreatedAt).ToListAsync(ct);
        return Results.Ok(sources.Select(s => ToDto(s, access.Slug, pipelines)).ToList());
    }

    private static async Task<IResult> CreateSource(NewIntakeSource req, CrmDb db, WorkspaceAccess access, IAuditLog audit,
        TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can add intake sources.");
        if (!Enum.TryParse<IntakeKind>(req.Kind, true, out var kind) || !Enum.IsDefined(kind))
            return CrmResults.Invalid("kind", "Choose WebForm, Quiz, Zillow, MetaLeadAd or Api.");
        if (ValidateSource(req.Name, req.Tags) is { } problem) return problem;
        if (req.PipelineId is { } pid && !await db.Pipelines.AnyAsync(p => p.Id == pid, ct))
            return CrmResults.Invalid("pipelineId", "Choose a pipeline of this workspace.");

        var key = NewKey();
        var source = new IntakeSource
        {
            Kind = kind, Name = req.Name!.Trim(), KeyHash = Hash(key), KeyPrefix = key[..10], PipelineId = req.PipelineId,
            Tags = TagList.Merge(req.Tags), CreatedAt = clock.GetUtcNow().UtcDateTime
        };
        db.IntakeSources.Add(source);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Create", "IntakeSource", source.Id.ToString(), $"{access.AuditTag} {kind} \"{source.Name}\"");
        var pipelines = await db.Pipelines.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        return Results.Created($"/api/crm/w/{access.Slug}/intake/sources/{source.Id}",
            new IntakeSourceWithKey(ToDto(source, access.Slug, pipelines), key));
    }

    private static async Task<IResult> UpdateSource(Guid id, IntakeSourceUpdate req, CrmDb db, WorkspaceAccess access, IAuditLog audit,
        CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change intake sources.");
        if (ValidateSource(req.Name, req.Tags) is { } problem) return problem;
        var source = await db.IntakeSources.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (source is null) return CrmResults.NotFound("Intake source");
        if (req.PipelineId is { } pid && !await db.Pipelines.AnyAsync(p => p.Id == pid, ct))
            return CrmResults.Invalid("pipelineId", "Choose a pipeline of this workspace.");

        source.Name = req.Name!.Trim();
        source.PipelineId = req.PipelineId;
        source.Tags = TagList.Merge(req.Tags);
        source.Active = req.Active;
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Update", "IntakeSource", id.ToString(), $"{access.AuditTag} \"{source.Name}\" {(source.Active ? "on" : "off")}");
        var pipelines = await db.Pipelines.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        return Results.Ok(ToDto(source, access.Slug, pipelines));
    }

    private static async Task<IResult> RotateKey(Guid id, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can change intake keys.");
        var source = await db.IntakeSources.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (source is null) return CrmResults.NotFound("Intake source");
        var key = NewKey();
        source.KeyHash = Hash(key);
        source.KeyPrefix = key[..10];
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("RotateKey", "IntakeSource", id.ToString(), $"{access.AuditTag} \"{source.Name}\"");
        var pipelines = await db.Pipelines.AsNoTracking().ToDictionaryAsync(p => p.Id, p => p.Name, ct);
        return Results.Ok(new IntakeSourceWithKey(ToDto(source, access.Slug, pipelines), key));
    }

    /// Runs the source's built-in sample payload through exactly the path a real delivery takes.
    private static async Task<IResult> SendSample(Guid id, CrmDb db, WorkspaceAccess access, IntakeService intake, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can send sample leads.");
        var source = await db.IntakeSources.FirstOrDefaultAsync(s => s.Id == id, ct);
        if (source is null) return CrmResults.NotFound("Intake source");
        using var doc = JsonDocument.Parse(SamplePayloads.For(source.Kind));
        return await RunAsync(source, doc.RootElement, intake, ct);
    }

    private static async Task<IResult> ListEvents(CrmDb db, WorkspaceAccess access, int? take, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can read the intake log.");
        var events = await db.IntakeEvents.AsNoTracking().OrderByDescending(e => e.Id).Take(Math.Clamp(take ?? 50, 1, 200)).ToListAsync(ct);
        var contactIds = events.Where(e => e.ContactId != null).Select(e => e.ContactId!.Value).Distinct().ToList();
        var leadIds = events.Where(e => e.LeadId != null).Select(e => e.LeadId!.Value).Distinct().ToList();
        var sources = await db.IntakeSources.AsNoTracking().ToDictionaryAsync(s => s.Id, s => s.Name, ct);
        var members = await db.Members.AsNoTracking().ToDictionaryAsync(m => m.Id, m => m.DisplayName, ct);
        var contacts = await db.Contacts.AsNoTracking().Where(c => contactIds.Contains(c.Id))
            .ToDictionaryAsync(c => c.Id, c => (c.FirstName + " " + c.LastName).Trim(), ct);
        var leads = await db.Leads.AsNoTracking().Where(l => leadIds.Contains(l.Id)).ToDictionaryAsync(l => l.Id, l => l.Title, ct);

        return Results.Ok(events.Select(e => new IntakeEventRow(e.Id, e.ReceivedAt, e.Channel,
            e.SourceId is { } s ? sources.GetValueOrDefault(s) : e.Channel == IntakeChannel.Csv.Channel ? "CSV import" : null,
            e.Outcome.ToString(), e.Reason,
            e.ContactId, e.ContactId is { } c ? contacts.GetValueOrDefault(c) : null,
            e.LeadId, e.LeadId is { } l ? leads.GetValueOrDefault(l) : null,
            e.AssignedMemberId is { } m ? members.GetValueOrDefault(m) : null, e.Summary)).ToList());
    }

    // ---- CSV import ----

    /// Multipart upload (field "file") or a text/csv body, up to 1 MB and 1,000 rows.
    /// dryRun=true (the default) only previews; dryRun=false imports each row through the intake path.
    private static async Task<IResult> ImportContacts(HttpRequest request, bool? dryRun, CrmDb db, WorkspaceAccess access,
        IntakeService intake, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can import contacts.");
        string text;
        if (request.HasFormContentType)
        {
            var form = await request.ReadFormAsync(ct);
            var file = form.Files.GetFile("file");
            if (file is null || file.Length == 0) return CrmResults.Invalid("file", "Choose a CSV file.");
            if (file.Length > MaxCsvBytes) return CrmResults.Invalid("file", "The file is over 1 MB. Split it into smaller files.");
            using var reader = new StreamReader(file.OpenReadStream(), Encoding.UTF8, detectEncodingFromByteOrderMarks: true);
            text = await reader.ReadToEndAsync(ct);
        }
        else
        {
            var bytes = await ReadLimitedAsync(request, MaxCsvBytes, ct);
            if (bytes is null) return CrmResults.Invalid("file", "The file is over 1 MB. Split it into smaller files.");
            text = Encoding.UTF8.GetString(bytes);
        }

        ImportMapping.Mapped mapped;
        try { mapped = ImportMapping.Read(CsvTable.Parse(text)); }
        catch (FormatException e) { return CrmResults.Invalid("file", e.Message); }
        if (mapped.Leads.Count == 0) return CrmResults.Invalid("file", "The file has a header row but no contacts.");

        var preview = await intake.PreviewAsync(mapped.Leads, ct);
        if (dryRun ?? true)
            return Results.Ok(new ImportResponse(true, mapped.MappedColumns, mapped.IgnoredColumns, preview, []));

        var results = new List<ImportRowResult>();
        for (var i = 0; i < mapped.Leads.Count; i++)
        {
            var r = await intake.ProcessAsync(mapped.Leads[i], IntakeChannel.Csv, null, ct, auditEach: false);
            results.Add(new ImportRowResult(preview[i].Row, r.Outcome, r.Reason, r.ContactId, r.LeadId, r.AssignedTo));
            db.ChangeTracker.Clear();   // keep the context small over a long file
        }
        var counts = string.Join(", ", results.GroupBy(r => r.Outcome).Select(g => $"{g.Count()} {g.Key.ToLowerInvariant()}"));
        await audit.WriteAsync("Import", "Contact", "csv", $"{access.AuditTag} {results.Count} rows: {counts}");
        return Results.Ok(new ImportResponse(false, mapped.MappedColumns, mapped.IgnoredColumns, preview, results));
    }

    // ---- public webhook ----

    private static async Task<IResult> Receive(string ws, HttpRequest request, CrmDb db, WorkspaceAccess access,
        IntakeService intake, CancellationToken ct)
    {
        var found = await FindSourceAsync(ws, request.Headers[KeyHeader].FirstOrDefault() ?? request.Query["key"].FirstOrDefault(), db, ct);
        if (found.Error is { } error) return error;
        var (workspace, source) = (found.Workspace!, found.Source!);
        if (!source.Active) return Results.Problem("This intake source is switched off.", statusCode: StatusCodes.Status403Forbidden);
        if (request.ContentLength > MaxHookBytes)
            return Results.Problem("The payload is over 64 KB.", statusCode: StatusCodes.Status413PayloadTooLarge);

        JsonElement body;
        if (request.HasFormContentType)
        {
            // A plain HTML <form method="post"> sends url-encoded fields; read them as one flat object.
            var form = await request.ReadFormAsync(ct);
            body = JsonSerializer.SerializeToElement(form.ToDictionary(f => f.Key, f => f.Value.ToString()));
        }
        else
        {
            var bytes = await ReadLimitedAsync(request, MaxHookBytes, ct);
            if (bytes is null) return Results.Problem("The payload is over 64 KB.", statusCode: StatusCodes.Status413PayloadTooLarge);
            try
            {
                using var doc = JsonDocument.Parse(bytes);
                body = doc.RootElement.Clone();
            }
            catch (JsonException)
            {
                return Results.Problem("The body is not valid JSON.", statusCode: StatusCodes.Status400BadRequest);
            }
        }

        access.Set(workspace, null, MemberRole.Manager);   // intake acts for the workspace, not for a person
        return await RunAsync(source, body, intake, ct);
    }

    /// Meta checks a webhook URL with GET ?hub.mode=subscribe&hub.verify_token=...&hub.challenge=...
    /// Here the verify token is the source's key, so the check passes only for that source.
    private static async Task<IResult> VerifyMeta(string ws, HttpRequest request, CrmDb db, CancellationToken ct)
    {
        var q = request.Query;
        if (q["hub.mode"] != "subscribe" || string.IsNullOrEmpty(q["hub.challenge"]))
            return Results.Problem("Send hub.mode=subscribe with hub.verify_token and hub.challenge.", statusCode: StatusCodes.Status400BadRequest);
        var found = await FindSourceAsync(ws, q["hub.verify_token"].FirstOrDefault(), db, ct);
        if (found.Error is not null || found.Source!.Kind != IntakeKind.MetaLeadAd || !found.Source.Active)
            return Results.Problem("Verify token not recognised.", statusCode: StatusCodes.Status403Forbidden);
        return Results.Text(q["hub.challenge"].ToString(), "text/plain");
    }

    internal sealed record Found(Workspace? Workspace, IntakeSource? Source, IResult? Error);

    internal static async Task<Found> FindSourceAsync(string slug, string? key, CrmDb db, CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().FirstOrDefaultAsync(w => w.Slug == slug.ToLowerInvariant(), ct);
        if (ws is null) return new(null, null, Results.Problem("Workspace not found.", statusCode: StatusCodes.Status404NotFound));
        if (string.IsNullOrWhiteSpace(key) || key.Length > 100) return new(ws, null, WrongKey());
        var hash = Hash(key.Trim());
        var source = await db.IntakeSources.IgnoreQueryFilters().FirstOrDefaultAsync(s => s.KeyHash == hash, ct);
        // A key from another workspace gets the same answer as a wrong key.
        return source is null || source.WorkspaceId != ws.Id ? new(ws, null, WrongKey()) : new(ws, source, null);
    }

    private static IResult WrongKey() =>
        Results.Problem($"Missing or wrong intake key. Send it as the {KeyHeader} header or ?key=.", statusCode: StatusCodes.Status401Unauthorized);

    private static async Task<IResult> RunAsync(IntakeSource source, JsonElement body, IntakeService intake, CancellationToken ct)
    {
        var parsed = IntakeAdapters.Parse(source.Kind, body);
        if (parsed.Error is { } error) return Results.Problem(error, statusCode: StatusCodes.Status400BadRequest);
        var channel = IntakeChannel.For(source.Kind);
        var results = new List<IntakeResult>();
        foreach (var lead in parsed.Leads.Take(20))   // Meta batches several leads in one delivery
            results.Add(await intake.ProcessAsync(lead, channel, source, ct));
        return Results.Json(new HookResponse(results), statusCode: StatusCodes.Status202Accepted);
    }

    // ---- helpers ----

    private static IResult? ValidateSource(string? name, List<string>? tags)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Trim().Length > 80) return CrmResults.Invalid("name", "Enter a name of up to 80 characters.");
        if (tags is { Count: > 10 }) return CrmResults.Invalid("tags", "Up to 10 tags.");
        return null;
    }

    private static IntakeSourceDto ToDto(IntakeSource s, string slug, IReadOnlyDictionary<Guid, string> pipelines) =>
        new(s.Id, s.Kind.ToString(), s.Name, s.KeyPrefix, s.PipelineId,
            s.PipelineId is { } p ? pipelines.GetValueOrDefault(p) : null, s.Tags, s.Active, s.CreatedAt, s.LastReceivedAt,
            s.ReceivedCount, $"/api/hooks/{slug}");

    /// gdk_ plus 32 random bytes, URL-safe. Shown once; only its SHA-256 is stored.
    internal static string NewKey() => "gdk_" + Base64Url.EncodeToString(RandomNumberGenerator.GetBytes(32));

    internal static string Hash(string key) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)));

    private static async Task<byte[]?> ReadLimitedAsync(HttpRequest request, int max, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        var buffer = new byte[16 * 1024];
        int read;
        while ((read = await request.Body.ReadAsync(buffer, ct)) > 0)
        {
            if (ms.Length + read > max) return null;
            ms.Write(buffer, 0, read);
        }
        return ms.ToArray();
    }
}
