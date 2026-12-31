using System.Security.Claims;
using System.Text.Json;
using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.ClientPacks;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Endpoints;

public sealed record PackRow(Guid Id, string Client, int Answered, int Questions, string? Stack, int Done, int Items, bool Sample, DateTime UpdatedAt, string UpdatedBy);
public sealed record PackItemRow(string Key, string Group, string Text, string Proof, string State, string Note, string? By, DateTime? At);
public sealed record PriceBookView(IReadOnlyList<Price> Prices, DateOnly Oldest, bool Stale);
public sealed record PackChoice(string Stack, string Name, string Why, string By, DateTime At);
public sealed record PackView(PackRow Pack, int Version, IReadOnlyDictionary<string, string> Answers, decimal? Hours, decimal? HourUsd, IReadOnlyList<QuestionGroup> Groups,
    IReadOnlyList<string> Missing, IReadOnlyList<StackView> Stacks, string? Recommended, PackChoice? Choice, IReadOnlyList<PackItemRow> Checklist, PriceBookView PriceBook);

public sealed record PackCreateBody(string? Client);
public sealed record PackSaveBody(int Version, string? Client, Dictionary<string, string?>? Answers, decimal? Hours, decimal? HourUsd);
public sealed record PackChoiceBody(int Version, string? Stack, string? Why);
public sealed record PackTickBody(string? Item, string? State, string? Note);

/// Day 37: client packs. Members read; anyone who works in the workspace fills them in; a manager deletes. Claude's connector may only read.
public static class ClientPackEndpoints
{
    private const int MaxPacks = 200, MaxWhy = 300, MaxNote = 200;
    private const string ReadOnly = "Your role in this workspace is read-only.";

    public static void MapClientPackEndpoints(this RouteGroupBuilder w)
    {
        w.MapGet("/client-packs", List);
        w.MapGet("/client-packs/{id:guid}", One);
        w.MapPost("/client-packs", Create);
        w.MapPut("/client-packs/{id:guid}", Save);
        w.MapPost("/client-packs/{id:guid}/choice", Choose);
        w.MapPost("/client-packs/{id:guid}/ticks", Tick);
        w.MapDelete("/client-packs/{id:guid}", Delete);
    }

    private static Dictionary<string, string> Read(ClientPack p) => JsonSerializer.Deserialize<Dictionary<string, string>>(p.Answers) ?? [];

    private static PackRow Row(ClientPack p, IReadOnlyCollection<string> ticked)
    {
        var values = Read(p);
        var items = HandoverRules.For(new(values), p.Stack);
        return new(p.Id, p.Client, values.Count(v => v.Value.Length > 0), PackQuestions.All.Count, p.Stack.Length > 0 ? CostRules.Name(p.Stack) : null,
            items.Count(i => ticked.Contains(i.Key)), items.Count, p.Sample, p.UpdatedAt, p.UpdatedBy);
    }

    private static async Task<IResult> List(CrmDb db, CancellationToken ct)
    {
        var packs = await db.ClientPacks.AsNoTracking().OrderByDescending(p => p.UpdatedAt).Take(MaxPacks).ToListAsync(ct);
        var ids = packs.Select(p => p.Id).ToList();
        var ticks = (await db.ClientPackTicks.AsNoTracking().Where(t => ids.Contains(t.PackId)).Select(t => new { t.PackId, t.Item }).ToListAsync(ct)).ToLookup(t => t.PackId, t => t.Item);
        return Results.Ok(packs.Select(p => Row(p, ticks[p.Id].ToHashSet())).ToList());
    }

    private static async Task<IResult> One(Guid id, CrmDb db, WorkspaceAccess access, TimeProvider clock, CancellationToken ct) =>
        await db.ClientPacks.AsNoTracking().FirstOrDefaultAsync(p => p.Id == id, ct) is { } p ? Results.Ok(await ViewAsync(db, access, p, clock, ct)) : CrmResults.NotFound("Client pack");

    private static async Task<PackView> ViewAsync(CrmDb db, WorkspaceAccess access, ClientPack p, TimeProvider clock, CancellationToken ct)
    {
        var values = Read(p);
        var a = new PackAnswers(values);
        var ticks = await db.ClientPackTicks.AsNoTracking().Where(t => t.PackId == p.Id).ToDictionaryAsync(t => t.Item, ct);
        // what the AI really cost here: the call summaries of Day 14, the only ones logged one by one for each customer
        var costs = await db.Calls.AsNoTracking().Where(c => c.AiCostUsd > 0).OrderByDescending(c => c.Id).Take(200).Select(c => c.AiCostUsd!.Value).ToListAsync(ct);
        var ai = costs.Count >= CostRules.MinMeasured ? new AiUnit(Math.Round(costs.Average(), 6), costs.Count) : new AiUnit(CostRules.AssumedAiUsd, 0);
        var stacks = StackRules.Compare(a, ai);
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(x => x.Id == access.WorkspaceId, ct);
        var today = BookingRules.Today(ws, clock.GetUtcNow().UtcDateTime);
        var checklist = HandoverRules.For(a, p.Stack).Select(i => ticks.TryGetValue(i.Key, out var t)
            ? new PackItemRow(i.Key, i.Group, i.Text, i.Proof, t.NotNeeded ? "NotNeeded" : "Done", t.Note, t.By, t.At) : new PackItemRow(i.Key, i.Group, i.Text, i.Proof, "Open", "", null, null)).ToList();
        return new(Row(p, ticks.Keys), p.Version, values, p.Hours, p.HourUsd, PackQuestions.Groups, StackRules.Missing(a), stacks, StackRules.Recommend(a, stacks),
            p.Stack.Length > 0 ? new(p.Stack, CostRules.Name(p.Stack), p.StackWhy ?? "", p.StackBy ?? "", p.StackAt ?? p.UpdatedAt) : null, checklist,
            new(PriceBook.All, PriceBook.Oldest, PriceBook.IsStale(today)));
    }

    private static async Task<string> Who(CrmDb db, WorkspaceAccess access, ClaimsPrincipal user, CancellationToken ct)
    {
        var name = access.MemberId is { } m ? await db.Members.AsNoTracking().Where(x => x.Id == m).Select(x => x.DisplayName).FirstOrDefaultAsync(ct) : null;
        return CommerceRules.Cut(!string.IsNullOrWhiteSpace(name) ? name : user.FindFirstValue("name") ?? user.FindFirstValue("email") ?? "The team", 120);
    }

    private static string? ClientProblem(string client) => client.Length is < 2 or > PackQuestions.MaxClient ? $"Use 2 to {PackQuestions.MaxClient} characters."
        : PackQuestions.LooksSecret(client) ? "This looks like a key or a password." : null;

    private static async Task<IResult> Create(PackCreateBody req, CrmDb db, WorkspaceAccess access, ClaimsPrincipal user, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden(ReadOnly);
        var client = req.Client?.Trim() ?? "";
        if (ClientProblem(client) is { } problem) return CrmResults.Invalid("client", problem);
        if (await db.ClientPacks.CountAsync(ct) >= MaxPacks) return CrmResults.Conflict($"There are {MaxPacks} packs already. Delete one that is no longer needed.");
        var (now, by) = (clock.GetUtcNow().UtcDateTime, await Who(db, access, user, ct));
        var p = new ClientPack { Client = client, CreatedAt = now, CreatedBy = by, UpdatedAt = now, UpdatedBy = by };
        db.ClientPacks.Add(p);
        await db.SaveChangesAsync(ct);
        await audit.WriteAsync("Create", "ClientPack", p.Id.ToString(), $"{access.AuditTag} {client}");
        return Results.Ok(await ViewAsync(db, access, p, clock, ct));
    }

    /// Changes a pack that is still at the version the person was looking at.
    private static async Task<IResult> Change(Guid id, int version, string action, CrmDb db, WorkspaceAccess access, ClaimsPrincipal user, IAuditLog audit, TimeProvider clock,
        Action<ClientPack, DateTime, string> apply, CancellationToken ct)
    {
        const string changed = "Somebody else has changed this pack. Load it again and repeat your change.";
        var p = await db.ClientPacks.FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return CrmResults.NotFound("Client pack");
        if (p.Version != version) return CrmResults.Conflict(changed);
        var (now, by) = (clock.GetUtcNow().UtcDateTime, await Who(db, access, user, ct));
        apply(p, now, by);
        (p.Version, p.UpdatedAt, p.UpdatedBy) = (p.Version + 1, now, by);
        try { await db.SaveChangesAsync(ct); }
        catch (DbUpdateConcurrencyException) { return CrmResults.Conflict(changed); }
        await audit.WriteAsync(action, "ClientPack", id.ToString(), $"{access.AuditTag} {p.Client}");
        return Results.Ok(await ViewAsync(db, access, p, clock, ct));
    }

    private static async Task<IResult> Save(Guid id, PackSaveBody req, CrmDb db, WorkspaceAccess access, ClaimsPrincipal user, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden(ReadOnly);
        var client = req.Client?.Trim() ?? "";
        var errors = new Dictionary<string, string[]>();
        if (ClientProblem(client) is { } c) errors["client"] = [c];
        if (req.Hours is < 0 or > 10000) errors["hours"] = ["Use 0 to 10,000 hours."];
        if (req.HourUsd is < 0 or > 10000) errors["hourUsd"] = ["Use 0 to 10,000 dollars."];
        var answers = new Dictionary<string, string>();
        foreach (var (key, value) in req.Answers ?? [])
        {
            if (PackQuestions.Problem(key, value) is { } wrong) errors[key] = [PackQuestions.All.TryGetValue(key, out var q) ? $"{q.Text} {wrong}" : wrong];
            else if (value?.Trim() is { Length: > 0 } v) answers[key] = v;
        }
        if (errors.Count > 0) return Results.ValidationProblem(errors);
        return await Change(id, req.Version, "Update", db, access, user, audit, clock, (p, _, _) =>
        {
            (p.Client, p.Answers) = (client, JsonSerializer.Serialize(answers));
            (p.Hours, p.HourUsd) = (Round(req.Hours), Round(req.HourUsd));
        }, ct);
    }

    private static decimal? Round(decimal? n) => n is { } v ? Math.Round(v, 2) : null;

    private static async Task<IResult> Choose(Guid id, PackChoiceBody req, CrmDb db, WorkspaceAccess access, ClaimsPrincipal user, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden(ReadOnly);
        var (stack, why) = (req.Stack?.Trim() ?? "", req.Why?.Trim() ?? "");
        if (!CostRules.Stacks.Contains(stack)) return CrmResults.Invalid("stack", "Choose one of the stacks.");
        if (why.Length is < 3 or > MaxWhy) return CrmResults.Invalid("why", $"Give the reason in 3 to {MaxWhy} characters. It stands in the client's report.");
        if (PackQuestions.TextProblem(why) is { } problem) return CrmResults.Invalid("why", problem);
        return await Change(id, req.Version, "Choose", db, access, user, audit, clock, (p, now, by) => (p.Stack, p.StackWhy, p.StackBy, p.StackAt) = (stack, why, by, now), ct);
    }

    private static async Task<IResult> Tick(Guid id, PackTickBody req, CrmDb db, WorkspaceAccess access, ClaimsPrincipal user, IAuditLog audit, TimeProvider clock, CancellationToken ct)
    {
        if (!access.CanEdit) return CrmResults.Forbidden(ReadOnly);
        var (item, state, note) = (req.Item ?? "", req.State ?? "", req.Note?.Trim() ?? "");
        if (HandoverRules.All.All(i => i.Key != item)) return CrmResults.Invalid("item", "This item isn't on the checklist.");
        if (state is not ("Done" or "NotNeeded" or "Open")) return CrmResults.Invalid("state", "Use Done, NotNeeded or Open.");
        if (note.Length > MaxNote) return CrmResults.Invalid("note", $"Use at most {MaxNote} characters.");
        if (PackQuestions.TextProblem(note) is { } problem) return CrmResults.Invalid("note", problem);
        if (state == "NotNeeded" && note.Length < 3) return CrmResults.Invalid("note", "Say why it isn't needed.");
        var p = await db.ClientPacks.AsNoTracking().FirstOrDefaultAsync(x => x.Id == id, ct);
        if (p is null) return CrmResults.NotFound("Client pack");

        if (state == "Open") await db.ClientPackTicks.Where(t => t.PackId == id && t.Item == item).ExecuteDeleteAsync(ct);
        else
        {
            var (now, by, notNeeded) = (clock.GetUtcNow().UtcDateTime, await Who(db, access, user, ct), state == "NotNeeded");
            Task<int> Overwrite() => db.ClientPackTicks.Where(t => t.PackId == id && t.Item == item).ExecuteUpdateAsync(u => u.SetProperty(t => t.NotNeeded, notNeeded)
                .SetProperty(t => t.Note, note).SetProperty(t => t.At, now).SetProperty(t => t.By, by), ct);
            if (await Overwrite() == 0)
            {
                db.ClientPackTicks.Add(new() { PackId = id, Item = item, NotNeeded = notNeeded, Note = note, At = now, By = by });
                try { await db.SaveChangesAsync(ct); }
                catch (DbUpdateException) { db.ChangeTracker.Clear(); await Overwrite(); }   // two people ticked it at the same moment
            }
        }
        await audit.WriteAsync("Tick", "ClientPack", id.ToString(), $"{access.AuditTag} {item}: {state}");
        return Results.Ok(await ViewAsync(db, access, p, clock, ct));
    }

    private static async Task<IResult> Delete(Guid id, CrmDb db, WorkspaceAccess access, IAuditLog audit, CancellationToken ct)
    {
        if (!access.CanManage) return CrmResults.Forbidden("Only a workspace manager can delete a client pack.");
        if (await db.ClientPacks.Where(p => p.Id == id).ExecuteDeleteAsync(ct) == 0) return CrmResults.NotFound("Client pack");
        await audit.WriteAsync("Delete", "ClientPack", id.ToString(), access.AuditTag);
        return Results.NoContent();
    }
}
