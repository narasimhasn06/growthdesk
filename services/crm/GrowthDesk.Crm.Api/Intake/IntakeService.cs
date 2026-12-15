using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Endpoints;
using GrowthDesk.Crm.Api.Scoring;
using GrowthDesk.Shared.Audit;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Intake;

/// The one path every outside lead takes, whatever sent it:
/// 1. reject spam and leads with no usable email or phone;
/// 2. normalise the email (lower case) and phone (E.164, in the workspace's country);
/// 3. a repeat of an external id is a Duplicate: same contact and lead, nothing new saved;
/// 4. match an existing contact by email or phone and merge into it, else create one;
/// 5. an open lead for that contact in the same pipeline gets the new enquiry added to its notes,
///    else a new lead starts in the first open stage (or the stage named in the payload);
/// 6. a new lead goes to the member named in the payload, else the contact's existing owner,
///    else the next seat in round-robin order, else nobody;
/// 7. every lead, kept or rejected, leaves one row in the intake log.
/// Day 5: consent boxes ticked on the form are recorded with their source and time (step 4), and the lead is
/// scored once it is saved (after step 7).
/// Steps 3 to 7 run under a per-workspace lock, so two deliveries of one lead can't create two contacts.
public sealed class IntakeService(CrmDb db, WorkspaceAccess access, IAuditLog audit, TimeProvider clock,
    ConsentService consent, ScoringService scoring)
{
    public async Task<IntakeResult> ProcessAsync(IntakeLead input, IntakeChannel channel, IntakeSource? source, CancellationToken ct,
        bool auditEach = true)
    {
        if (!access.IsSet) throw new InvalidOperationException("Set the workspace before processing a lead.");
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        var now = clock.GetUtcNow().UtcDateTime;

        if (input.Spam) return await RejectAsync(channel, source, input, now, "Honeypot field was filled in (spam).", ct);

        var email = CleanEmail(input.Email);
        var phone = PhoneNumbers.Normalize(input.Phone, ws.DefaultCountry);
        var problems = new List<string>();
        if (input.Email is not null && email is null) problems.Add("email not valid");
        if (input.Phone is not null && phone is null) problems.Add($"phone not understood for {Country(ws)}");
        if (email is null && phone is null)
            return await RejectAsync(channel, source, input, now,
                "No usable email or phone number" + (problems.Count > 0 ? $" ({string.Join(", ", problems)})." : "."), ct);

        var (first, last) = Names(input, email);
        var label = Cut(input.Source ?? channel.DefaultSource, 40);
        var tags = TagList.Merge([channel.AutoTag], source?.Tags, input.Tags);
        var externalId = input.ExternalId is { } ext ? Cut(ext, 120) : null;

        await using var tx = await db.Database.BeginTransactionAsync(ct);
        var lockKey = ws.Id.ToString();
        await db.Database.ExecuteSqlAsync($"SELECT pg_advisory_xact_lock(hashtextextended({lockKey}, 0))", ct);

        // 3. webhook retry
        var sourceId = source?.Id;
        if (externalId is not null)
        {
            var seen = await db.IntakeEvents.AsNoTracking()
                .Where(e => e.SourceId == sourceId && e.ExternalId == externalId)
                .FirstOrDefaultAsync(ct);
            if (seen is not null)
                return new IntakeResult(seen.Id, nameof(IntakeOutcome.Duplicate), "Seen before: this external id was already received.",
                    seen.ContactId, seen.LeadId, null);
        }

        // 4. match by email or phone across the whole workspace, not only what the caller could see
        var matches = await db.Contacts.IgnoreQueryFilters()
            .Where(c => c.WorkspaceId == ws.Id
                && ((email != null && c.Email == email) || (phone != null && c.Phone == phone)))
            .OrderBy(c => c.CreatedAt)
            .ToListAsync(ct);
        var contact = matches.FirstOrDefault(c => email != null && c.Email == email) ?? matches.FirstOrDefault();
        var outcome = contact is null ? IntakeOutcome.Created : IntakeOutcome.Merged;
        var notes = new List<string>();
        if (problems.Count > 0) notes.Add($"Ignored: {string.Join(", ", problems)}.");

        if (contact is null)
        {
            contact = new Contact
            {
                FirstName = first, LastName = last, Email = email, Phone = phone, Company = CutOrNull(input.Company, 120),
                Source = label, Tags = tags, CreatedAt = now, UpdatedAt = now
            };
            db.Contacts.Add(contact);
        }
        else
        {
            if (contact.Email is null && email is not null) contact.Email = email;
            if (contact.Phone is null && phone is not null) contact.Phone = phone;
            if (contact.LastName.Length == 0 && last.Length > 0) contact.LastName = last;
            contact.Company ??= CutOrNull(input.Company, 120);
            contact.Tags = TagList.Merge(contact.Tags, tags);
            contact.UpdatedAt = now;
            notes.Add(matches.Count > 1 ? $"Matched {matches.Count} contacts; used the email match." : "Matched an existing contact.");
        }
        if (await RecordConsentAsync(contact, input, channel, source, externalId, now, ct) is { } consentNote) notes.Add(consentNote);

        // 5. pipeline and stage
        var pipelines = await db.Pipelines.Include(p => p.Stages).OrderByDescending(p => p.IsDefault).ThenBy(p => p.Position).ToListAsync(ct);
        var pipeline = Named(pipelines, input.Pipeline, p => p.Name)
            ?? pipelines.FirstOrDefault(p => p.Id == source?.PipelineId)
            ?? pipelines.FirstOrDefault();
        if (pipeline is null)
        {
            await tx.RollbackAsync(ct);
            db.ChangeTracker.Clear();
            return await RejectAsync(channel, source, input, now, "This workspace has no pipeline to put the lead in.", ct);
        }
        if (input.Pipeline is not null && !pipeline.Name.Equals(input.Pipeline, StringComparison.OrdinalIgnoreCase))
            notes.Add($"No pipeline called \"{Cut(input.Pipeline, 40)}\"; used {pipeline.Name}.");

        Lead? lead = null;
        if (outcome == IntakeOutcome.Merged)
            lead = await db.Leads.IgnoreQueryFilters()
                .Where(l => l.WorkspaceId == ws.Id && l.ContactId == contact.Id && l.PipelineId == pipeline.Id && l.Stage!.Kind == StageKind.Open)
                .OrderByDescending(l => l.UpdatedAt)
                .FirstOrDefaultAsync(ct);

        WorkspaceMember? assignee;
        if (lead is not null)
        {
            if (input.Notes is not null)
                lead.Notes = Cut(string.Join("\n\n", new[] { lead.Notes, $"{now:yyyy-MM-dd HH:mm} UTC, {label}:\n{input.Notes}" }
                    .Where(n => !string.IsNullOrEmpty(n))), 2000, keepEnd: true);
            lead.UpdatedAt = now;
            assignee = lead.AssignedMemberId is { } mid ? await db.Members.FirstOrDefaultAsync(m => m.Id == mid, ct) : null;
            notes.Add("Added to the open lead in this pipeline.");
        }
        else
        {
            var stage = Named(pipeline.Stages, input.Stage, s => s.Name)
                ?? pipeline.Stages.Where(s => s.Kind == StageKind.Open).MinBy(s => s.Position)
                ?? pipeline.Stages.MinBy(s => s.Position)!;
            if (input.Stage is not null && !stage.Name.Equals(input.Stage, StringComparison.OrdinalIgnoreCase))
                notes.Add($"No stage called \"{Cut(input.Stage, 40)}\"; used {stage.Name}.");

            // 6. routing
            assignee = await ChooseAssigneeAsync(ws, contact, outcome == IntakeOutcome.Merged, input.AssignTo, notes, ct);
            if (assignee is not null)
            {
                assignee.LastLeadAssignedAt = now;
                contact.OwnerMemberId ??= assignee.Id;
            }

            lead = new Lead
            {
                ContactId = contact.Id, PipelineId = pipeline.Id, StageId = stage.Id,
                Title = Cut(input.Title ?? $"{label}: {first} {last}".Trim(), 160),
                Value = input.Value is >= 0 and <= 999_999_999 ? input.Value : null,
                Source = label, Notes = CutOrNull(input.Notes, 2000), AssignedMemberId = assignee?.Id,
                CreatedAt = now, UpdatedAt = now, StageChangedAt = now
            };
            db.Leads.Add(lead);
            db.StageChanges.Add(new LeadStageChange { LeadId = lead.Id, ToStageId = stage.Id, At = now, By = $"Intake ({channel.Channel})" });
        }

        // 7. log it
        var ev = new IntakeEvent
        {
            SourceId = sourceId, Channel = channel.Channel, ExternalId = externalId, ReceivedAt = now, Outcome = outcome,
            Reason = notes.Count > 0 ? Cut(string.Join(" ", notes), 200) : null,
            ContactId = contact.Id, LeadId = lead.Id, AssignedMemberId = assignee?.Id,
            Summary = Summary(email, phone, contact.Tags.Count, pipeline.Name)
        };
        db.IntakeEvents.Add(ev);
        Touch(source, now);
        await db.SaveChangesAsync(ct);
        await tx.CommitAsync(ct);

        // Rules score straight away; an AI reason (single leads only, not imports) follows in the background.
        var scored = await scoring.RescoreLeadAsync(lead.Id, askAi: auditEach, ct);

        if (auditEach)
            await audit.WriteAsync("Intake", "Lead", lead.Id.ToString(),
                $"{access.AuditTag} {channel.Channel} {outcome} -> {assignee?.DisplayName ?? "unassigned"}",
                userId: source is null ? null : "intake", userEmail: source is null ? null : $"intake: {source.Name}");
        return new IntakeResult(ev.Id, outcome.ToString(), ev.Reason, contact.Id, lead.Id, assignee?.DisplayName,
            scored?.Temperature.ToString());
    }

    /// Records the consent boxes ticked on this submission, on the channels the person gave an address for,
    /// skipping channels already granted. A person who opted out and ticks the box again has opted back in.
    private async Task<string?> RecordConsentAsync(Contact contact, IntakeLead input, IntakeChannel channel, IntakeSource? source,
        string? externalId, DateTime now, CancellationToken ct)
    {
        var wanted = new List<ConsentChannel>();
        if (input.ConsentAll) wanted.AddRange(ConsentService.BroadConsent(contact));
        foreach (var name in input.ConsentChannels)
            if (Enum.TryParse<ConsentChannel>(name, true, out var ch) && Enum.IsDefined(ch) && ConsentService.HasAddress(contact, ch))
                wanted.Add(ch);
        if (wanted.Count == 0) return null;

        var latest = await consent.LatestAsync(contact.Id, ct);
        var fresh = wanted.Distinct()
            .Where(ch => !(latest.TryGetValue(ch, out var r) && r.Status == ConsentStatus.Granted))
            .ToList();
        if (fresh.Count == 0) return null;
        var evidence = input.ConsentText is { } text
            ? $"Agreed to: \"{Cut(text, 240)}\""
            : "Consent box ticked on the submission" + (externalId is null ? "." : $" {Cut(externalId, 60)}.");
        consent.Grant(contact, fresh, $"{source?.Name ?? channel.DefaultSource}: consent box", evidence, $"Intake ({channel.Channel})", now);
        return $"Consent recorded: {string.Join(", ", fresh.Select(SendPolicy.Name))}.";
    }

    /// What an import would do, without saving: New, Merge (with a contact already here or an earlier row) or Skip.
    public async Task<IReadOnlyList<ImportPreviewRow>> PreviewAsync(IReadOnlyList<IntakeLead> rows, CancellationToken ct)
    {
        var ws = await db.Workspaces.AsNoTracking().SingleAsync(w => w.Id == access.WorkspaceId, ct);
        var existing = await db.Contacts.IgnoreQueryFilters().AsNoTracking()
            .Where(c => c.WorkspaceId == ws.Id)
            .Select(c => new { c.Email, c.Phone })
            .ToListAsync(ct);
        var emails = existing.Where(c => c.Email != null).Select(c => c.Email!).ToHashSet();
        var phones = existing.Where(c => c.Phone != null).Select(c => c.Phone!).ToHashSet();
        var seenEmail = new Dictionary<string, int>();
        var seenPhone = new Dictionary<string, int>();

        var result = new List<ImportPreviewRow>();
        for (var i = 0; i < rows.Count; i++)
        {
            var row = rows[i];
            var n = i + 2;                                // spreadsheet row number: the header is row 1
            var email = CleanEmail(row.Email);
            var phone = PhoneNumbers.Normalize(row.Phone, ws.DefaultCountry);
            var (first, last) = Names(row, email);
            var name = $"{first} {last}".Trim();
            var earlierRow = email is not null && seenEmail.TryGetValue(email, out var byEmail) ? byEmail
                : phone is not null && seenPhone.TryGetValue(phone, out var byPhone) ? byPhone : 0;
            string outcome, reason;
            if (email is null && phone is null)
            {
                outcome = "Skip";
                reason = row.Email is null && row.Phone is null ? "No email or phone." : "Email and phone not usable.";
            }
            else if ((email is not null && emails.Contains(email)) || (phone is not null && phones.Contains(phone)))
            {
                outcome = "Merge";
                reason = "Matches a contact already in this workspace.";
            }
            else if (earlierRow > 0)
            {
                outcome = "Merge";
                reason = $"Same person as row {earlierRow}.";
            }
            else
            {
                outcome = "New";
                reason = row.Phone is not null && phone is null ? $"Phone not understood for {Country(ws)}; kept the email." : "";
            }
            if (email is not null) seenEmail.TryAdd(email, n);
            if (phone is not null) seenPhone.TryAdd(phone, n);
            result.Add(new ImportPreviewRow(n, name, email, phone, row.Stage, row.AssignTo, outcome, reason));
        }
        return result;
    }

    private async Task<WorkspaceMember?> ChooseAssigneeAsync(Workspace ws, Contact contact, bool existingContact,
        string? assignTo, List<string> notes, CancellationToken ct)
    {
        var members = await db.Members.Where(m => m.Active && m.Role != MemberRole.Viewer).ToListAsync(ct);

        if (!string.IsNullOrWhiteSpace(assignTo))
        {
            var wanted = assignTo.Trim();
            var named = members.FirstOrDefault(m => m.Email.Equals(wanted, StringComparison.OrdinalIgnoreCase)
                || m.DisplayName.Equals(wanted, StringComparison.OrdinalIgnoreCase));
            if (named is not null) return named;
            notes.Add($"No member called \"{Cut(wanted, 40)}\".");
        }

        if (existingContact)
        {
            // Sticky: someone already works this contact, so the new lead goes to them.
            var current = await db.Leads.IgnoreQueryFilters()
                .Where(l => l.WorkspaceId == ws.Id && l.ContactId == contact.Id && l.AssignedMemberId != null)
                .OrderByDescending(l => l.UpdatedAt)
                .Select(l => l.AssignedMemberId)
                .FirstOrDefaultAsync(ct);
            var owner = members.FirstOrDefault(m => m.Id == current) ?? members.FirstOrDefault(m => m.Id == contact.OwnerMemberId);
            if (owner is not null)
            {
                notes.Add($"Kept with {owner.DisplayName}, who already has this contact.");
                return owner;
            }
        }

        if (ws.RoutingMode != RoutingMode.RoundRobin) return null;
        // Round robin: the seat that has waited longest for a lead goes next (never had one = first).
        return members.Where(m => m.Role == MemberRole.Seat)
            .OrderBy(m => m.LastLeadAssignedAt ?? DateTime.MinValue)
            .ThenBy(m => m.AddedAt)
            .ThenBy(m => m.Id)
            .FirstOrDefault();
    }

    private async Task<IntakeResult> RejectAsync(IntakeChannel channel, IntakeSource? source, IntakeLead input, DateTime now,
        string reason, CancellationToken ct)
    {
        var ev = new IntakeEvent
        {
            SourceId = source?.Id, Channel = channel.Channel, ReceivedAt = now, Outcome = IntakeOutcome.Rejected,
            Reason = Cut(reason, 200), Summary = Summary(null, null, input.Tags.Count, null),
            // no ExternalId: a rejected lead sent again (fixed) must be able to get in
        };
        db.IntakeEvents.Add(ev);
        Touch(source, now);
        await db.SaveChangesAsync(ct);
        return new IntakeResult(ev.Id, nameof(IntakeOutcome.Rejected), ev.Reason, null, null, null);
    }

    private static void Touch(IntakeSource? source, DateTime now)
    {
        if (source is null) return;
        source.LastReceivedAt = now;
        source.ReceivedCount++;
    }

    private static string Summary(string? email, string? phone, int tags, string? pipeline)
    {
        var reach = string.Join("+", new[] { email is null ? null : "email", phone is null ? null : "phone" }.Where(x => x is not null));
        var parts = new List<string> { reach.Length == 0 ? "no contact details" : reach, $"{tags} tag{(tags == 1 ? "" : "s")}" };
        if (pipeline is not null) parts.Add(pipeline);
        return string.Join(" · ", parts);
    }

    internal static (string First, string Last) Names(IntakeLead l, string? email)
    {
        var first = l.FirstName?.Trim() ?? "";
        var last = l.LastName?.Trim() ?? "";
        if (first.Length == 0 && l.FullName is { } full)
        {
            var parts = full.Split(' ', 2, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            if (parts.Length > 0) first = parts[0];
            if (last.Length == 0 && parts.Length > 1) last = parts[1];
        }
        if (first.Length == 0 && email is not null)
        {
            // olivia.grant@example.com → Olivia Grant
            var bits = email.Split('@')[0].Split(['.', '_', '-'], StringSplitOptions.RemoveEmptyEntries);
            if (bits.Length > 0) first = Capitalise(bits[0]);
            if (last.Length == 0 && bits.Length > 1) last = Capitalise(bits[1]);
        }
        if (first.Length == 0) first = "Unknown";
        return (Cut(first, 80), Cut(last, 80));
    }

    internal static string? CleanEmail(string? email)
    {
        if (string.IsNullOrWhiteSpace(email)) return null;
        var e = email.Trim().ToLowerInvariant();
        if (e.StartsWith("mailto:", StringComparison.Ordinal)) e = e[7..];
        return WorkspaceEndpoints.IsEmail(e) ? e : null;
    }

    private static T? Named<T>(IEnumerable<T> items, string? name, Func<T, string> nameOf) where T : class =>
        string.IsNullOrWhiteSpace(name) ? null : items.FirstOrDefault(i => nameOf(i).Equals(name.Trim(), StringComparison.OrdinalIgnoreCase));

    private static string Country(Workspace ws) => ws.DefaultCountry.Length > 0 ? ws.DefaultCountry : "this workspace (no default country set)";

    private static string Capitalise(string s) => s.Length == 0 ? s : char.ToUpperInvariant(s[0]) + s[1..];

    internal static string Cut(string s, int max, bool keepEnd = false) =>
        s.Length <= max ? s : keepEnd ? s[^max..] : s[..max];

    private static string? CutOrNull(string? s, int max) =>
        string.IsNullOrWhiteSpace(s) ? null : Cut(s.Trim(), max);
}

public sealed record ImportPreviewRow(int Row, string Name, string? Email, string? Phone, string? Stage, string? AssignTo,
    string Outcome, string Reason);
