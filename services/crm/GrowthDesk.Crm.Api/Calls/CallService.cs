using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Intake;
using GrowthDesk.Crm.Api.Texter;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using GrowthDesk.Crm.Api.WarRoom;

namespace GrowthDesk.Crm.Api.Calls;

/// Twilio's To (the workspace's number) and From, when a call comes in: what should happen to it?
public sealed record CallIncoming(string? Account, string? From);

/// Ring: dial ForwardTo for RingSeconds; Missed: nobody to ring, say Say and hang up; Ignored: no workspace uses the number.
public sealed record CallPlan(string Action, string? ForwardTo, int RingSeconds, string Say, string? Reason);

/// How a call ended. Outcome is "answered" or "missed"; Reason is Twilio's DialCallStatus (no-answer, busy, failed…)
/// or why nobody was rung. CallSid makes a retried webhook a Duplicate.
public sealed record CallReport(string? Account, string? From, string? FromName, string? CallSid, string? Outcome, string? Reason,
    int? DurationSeconds, DateTime? At);

public sealed record CallResult(string Outcome, string Reason, Guid? CallId = null, Guid? ContactId = null, string? TextBack = null);

/// Day 12: the missed-call text-back rules. Pure, so the tests can check them without a database.
public static class CallRules
{
    public const string By = "Missed-call text-back";
    public const int RingSeconds = 20;
    public const int MaxText = 320;
    /// Someone who calls three times in an hour gets one text, not three.
    public static readonly TimeSpan RepeatWindow = TimeSpan.FromHours(4);

    public const string DefaultText =
        "Hi {first_name}, sorry we missed your call to {workspace}. How can we help? Reply here and we'll get straight back to you.";

    public static string Text(Workspace ws, string? firstName)
    {
        var template = string.IsNullOrWhiteSpace(ws.MissedCallText) ? DefaultText : ws.MissedCallText.Trim();
        var name = string.IsNullOrWhiteSpace(firstName) || firstName is "Unknown" ? "there" : firstName.Trim();
        return template.Replace("{first_name}", name, StringComparison.OrdinalIgnoreCase)
            .Replace("{workspace}", ws.Name, StringComparison.OrdinalIgnoreCase);
    }

    /// What the caller hears when nobody picks up.
    public static string Say(Workspace ws) =>
        $"Thanks for calling {ws.Name}. Sorry, nobody can take your call right now. " +
        (ws.MissedCallEnabled && !ws.IsPaused(PauseRules.TextBack) ? "We'll send you a text message so we can help." : "Please try again later.");

    public static CallPlan Plan(Workspace ws) => string.IsNullOrWhiteSpace(ws.MissedCallForwardTo)
        ? new("Missed", null, RingSeconds, Say(ws), "No phone to ring")
        : new("Ring", ws.MissedCallForwardTo.Trim(), RingSeconds, Say(ws), null);

    /// Twilio's DialCallStatus "completed" is a call someone took; anything else (no-answer, busy, failed, canceled) is missed.
    public static CallOutcome Outcome(string? outcome) =>
        outcome?.Trim().ToLowerInvariant() is "answered" or "completed" ? CallOutcome.Answered : CallOutcome.Missed;

    public static string? CleanReason(string? reason) =>
        string.IsNullOrWhiteSpace(reason) ? null : InboxText.Cut(reason.Trim().Replace('-', ' '), 60);
}

/// Files calls and sends the missed-call text: the caller becomes (or is matched to) a contact, the call goes in their
/// call log, and a missed call gets one SMS through the usual send check. The call opens the 24-hour reply window, so
/// no consent record is needed, but texting hours hold it back (a call at 23:00 is answered at 08:00). The team gets
/// an alert. The caller sets the workspace first.
public sealed class CallService(CrmDb db, WorkspaceAccess access, ConsentService consent, InboxService inbox, OutboxSignal outbox,
    ITeamAlerts alerts, TimeProvider clock, IConfiguration config, ILogger<CallService> log)
{
    public async Task<CallResult> ReportAsync(Workspace ws, CallReport r, CancellationToken ct)
    {
        var phone = PhoneNumbers.Normalize(r.From, ws.DefaultCountry);
        if (phone is null) return new("Ignored", "A withheld or unreadable number: there is nobody to text.");
        var sid = InboxText.CutOrNull(r.CallSid, 64);
        if (sid is not null && await db.Calls.IgnoreQueryFilters().AsNoTracking().AnyAsync(c => c.ExternalId == sid, ct))
            return new("Duplicate", "This call was filed before (a webhook retry).");

        var now = clock.GetUtcNow().UtcDateTime;
        var at = r.At is { } given && given <= now.AddMinutes(5) && given > now.AddDays(-1) ? DateTime.SpecifyKind(given, DateTimeKind.Utc) : now;
        var contact = await db.Contacts.Where(c => c.Phone == phone).OrderBy(c => c.CreatedAt).FirstOrDefaultAsync(ct);
        if (contact is null)
        {
            var (first, last) = InboxText.SplitName(r.FromName);
            contact = new Contact
            {
                FirstName = first, LastName = last, Phone = phone, Source = "Phone call", Tags = ["phone-call"],
                CreatedAt = now, UpdatedAt = now, OwnerMemberId = access.SeatMemberId,
            };
            db.Contacts.Add(contact);
        }

        var outcome = CallRules.Outcome(r.Outcome);
        var call = new CallLog
        {
            ContactId = contact.Id, ExternalId = sid, From = phone, To = InboxText.Cut(r.Account?.Trim() ?? "", 20), Outcome = outcome,
            Reason = outcome == CallOutcome.Missed ? CallRules.CleanReason(r.Reason) : null,
            DurationSeconds = r.DurationSeconds is >= 0 and < 86400 ? r.DurationSeconds : null, At = at,
        };
        db.Calls.Add(call);

        var allowed = false;
        if (outcome == CallOutcome.Missed && ws.MissedCallEnabled && !ws.IsPaused(PauseRules.TextBack))
        {
            var since = now - CallRules.RepeatWindow;
            var recent = await db.Calls.AsNoTracking()
                .Where(c => c.ContactId == contact.Id && c.OutboundId != null && c.At > since).MaxAsync(c => (DateTime?)c.At, ct);
            if (recent is { } last)
                call.TextBack = $"Skipped: texted after a missed call {SendPolicy.Ago(now - last)}.";
            else
            {
                var (check, _, _) = await consent.CheckAsync(contact, ConsentChannel.Sms, now, ct, at, liveWindow: false, inboundKind: "call");
                var outbound = InboxService.NewOutbound(contact, ConsentChannel.Sms, CallRules.Text(ws, contact.FirstName), null,
                    CallRules.By, check, now);
                db.Outbound.Add(outbound);
                await inbox.AttachAsync(outbound, contact, ct);
                call.OutboundId = outbound.Id;
                call.TextBack = InboxText.Cut(check.Verdict switch
                {
                    SendVerdict.Allowed => "Queued: it leaves within a minute.",
                    SendVerdict.Deferred => $"Deferred: {check.Reason}",
                    _ => $"Blocked: {check.Reason}",
                }, 200);
                allowed = check.Verdict == SendVerdict.Allowed;
            }
        }
        else if (outcome == CallOutcome.Missed)
            call.TextBack = ws.MissedCallEnabled ? "Paused: missed-call text-back is paused in the War room." : "Off: missed-call text-back is switched off for this workspace.";

        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();   // the same webhook, twice at once
            return new("Duplicate", "This call was filed at the same moment by another request.");
        }
        if (allowed) outbox.Wake();
        log.LogInformation("Call {Outcome} in {Workspace} for contact {Contact}{Reason}{TextBack}", outcome, ws.Slug, contact.Id,
            call.Reason is null ? "" : $" ({call.Reason})", call.TextBack is null ? "" : $"; text: {call.TextBack}");

        if (outcome == CallOutcome.Missed)
        {
            var appBase = (config["Journeys:AppBaseUrl"] ?? "http://localhost:5174").TrimEnd('/');
            var who = contact.FirstName is "" or "Unknown" ? "a new caller" : contact.FirstName;
            var text = $"📞 {ws.Name}: missed call from {who}{(call.Reason is null ? "" : $" ({call.Reason})")}.\n" +
                $"{call.TextBack ?? "No text sent."}\n{appBase}/contacts/{contact.Id}";
            var result = await alerts.SendAsync(text, ct);
            log.LogInformation("Missed-call alert for contact {Contact}: {Result}", contact.Id, result.Summary);
        }
        return new("Added", outcome == CallOutcome.Answered ? "Answered call filed." : "Missed call filed.", call.Id, contact.Id, call.TextBack);
    }
}
