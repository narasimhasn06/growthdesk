using GrowthDesk.Crm.Api.Consent;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Intake;
using GrowthDesk.Crm.Api.Texter;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GrowthDesk.Crm.Api.Bookings;

/// What to book: a start from the diary and who for. Phone is required (the confirmation goes by text).
public sealed record BookRequest(DateTime StartUtc, string? FirstName, string? LastName, string? Phone, string? Email, string? Notes);

/// Ok false: nothing changed, and Say is what to tell the caller (or the team) instead.
public sealed record BookingOutcome(bool Ok, string Say, Booking? Booking = null, Contact? Contact = null, string? TextStatus = null);

/// The caller as the diary knows them: their first name and upcoming bookings.
public sealed record CallerView(bool Known, string? FirstName, IReadOnlyList<Booking> Upcoming);

/// Day 13: the booking diary. The voice agent's tools and the team's Bookings screen both come through here, so a
/// booking always does the same things: the contact is matched by phone (or made), the slot is checked again, the
/// booking is saved (the database refuses a second Booked row at the same start), a confirmation text goes through the
/// usual send check and shows in the inbox thread, and the team gets an alert. A voice booking also files the call
/// (answered by the voice agent), which opens the 24-hour reply window for the text. The caller sets the workspace.
public sealed class BookingService(CrmDb db, ConsentService consent, InboxService inbox, OutboxSignal outbox, ITeamAlerts alerts,
    TimeProvider clock, IConfiguration config, WorkspaceAccess access, ILogger<BookingService> log)
{
    public async Task<List<(DateTime Start, int Minutes)>> BookedAsync(DateTime sinceUtc, CancellationToken ct) =>
        (await db.Bookings.AsNoTracking().Where(b => b.Status == BookingStatus.Booked && b.StartsAt >= sinceUtc.AddDays(-1))
            .Select(b => new { b.StartsAt, b.Minutes }).ToListAsync(ct))
        .Select(b => (b.StartsAt, b.Minutes)).ToList();

    public async Task<List<Slot>> FreeAsync(Workspace ws, DateOnly? day, string? part, int take, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return BookingRules.Free(ws, now, await BookedAsync(now, ct), day, part, take);
    }

    public async Task<Contact?> ContactByPhoneAsync(string phone, CancellationToken ct) =>
        await db.Contacts.Where(c => c.Phone == phone).OrderBy(c => c.CreatedAt).FirstOrDefaultAsync(ct);

    public async Task<List<Booking>> UpcomingAsync(Guid contactId, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        return await db.Bookings.AsNoTracking().Where(b => b.ContactId == contactId && b.Status == BookingStatus.Booked && b.StartsAt > now)
            .OrderBy(b => b.StartsAt).Take(5).ToListAsync(ct);
    }

    public async Task<CallerView> CallerAsync(Workspace ws, string? rawPhone, CancellationToken ct)
    {
        var phone = PhoneNumbers.Normalize(rawPhone, ws.DefaultCountry);
        if (phone is null || await ContactByPhoneAsync(phone, ct) is not { } c) return new(false, null, []);
        return new(true, c.FirstName is "" or "Unknown" ? null : c.FirstName, await UpcomingAsync(c.Id, ct));
    }

    public async Task<BookingOutcome> BookAsync(Workspace ws, BookRequest r, string by, string? conversationId, CancellationToken ct)
    {
        var voice = by == BookingRules.VoiceBy;
        var phone = PhoneNumbers.Normalize(r.Phone, ws.DefaultCountry);
        if (phone is null)
            return new(false, voice ? "I need a mobile number for the confirmation text. Could you say it again, with the area code?"
                : "Enter a mobile number with the area code: the confirmation goes by text.");
        var now = clock.GetUtcNow().UtcDateTime;
        var start = DateTime.SpecifyKind(r.StartUtc, DateTimeKind.Utc);
        var title = BookingRules.Title(ws);
        if (BookingRules.Problem(ws, start, now) is { } problem)
            return new(false, $"{problem} {await SuggestAsync(ws, ct)}".Trim());
        if (BookingRules.Overlaps(await BookedAsync(now, ct), start, ws.BookingMinutes))
            return new(false, $"Sorry, {BookingRules.Speak(ws, start)} has just been taken. {await SuggestAsync(ws, ct)}".Trim());

        var contact = await ContactByPhoneAsync(phone, ct);
        if (contact is not null)
        {
            var upcoming = await UpcomingAsync(contact.Id, ct);
            if (upcoming.Count > 0)
                return new(false, $"{BookingRules.Name(contact.FirstName)} already has a {Lower(upcoming[0].Title)} booked for " +
                    $"{BookingRules.Speak(ws, upcoming[0].StartsAt)}. To move it, cancel that one first, then book the new time.");
            if (contact.FirstName is "" or "Unknown" && !string.IsNullOrWhiteSpace(r.FirstName))
                (contact.FirstName, contact.LastName) = Names(r.FirstName, r.LastName);
            if (contact.Email is null && await FreeEmailAsync(r.Email, ct) is { } mail) contact.Email = mail;
            contact.UpdatedAt = now;
        }
        else
        {
            var (first, last) = Names(r.FirstName, r.LastName);
            contact = new Contact
            {
                FirstName = first, LastName = last, Phone = phone, Email = await FreeEmailAsync(r.Email, ct),
                Source = voice ? BookingRules.VoiceBy : "Booking", Tags = [voice ? "voice-agent" : "booking"],
                CreatedAt = now, UpdatedAt = now, OwnerMemberId = access.SeatMemberId,
            };
            db.Contacts.Add(contact);
        }

        var booking = new Booking
        {
            ContactId = contact.Id, Title = title, StartsAt = start, Minutes = ws.BookingMinutes, Status = BookingStatus.Booked,
            By = InboxText.Cut(by, 80), Notes = BookingRules.CleanNotes(r.Notes), ExternalId = InboxText.CutOrNull(conversationId, 64),
            CreatedAt = now,
        };
        db.Bookings.Add(booking);
        if (voice) await FileCallAsync(contact, phone, conversationId, now, ct);

        var (status, allowed) = await QueueTextAsync(ws, contact, BookingRules.ConfirmText(ws, contact.FirstName, title, start), by, voice, now,
            id => booking.OutboundId = id, ct);
        try
        {
            await db.SaveChangesAsync(ct);
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } pg
                                           && (pg.ConstraintName ?? "").Contains("bookings", StringComparison.OrdinalIgnoreCase))
        {
            db.ChangeTracker.Clear();   // two callers took the same slot at the same moment
            return new(false, $"Sorry, {BookingRules.Speak(ws, start)} has just been taken. {await SuggestAsync(ws, ct)}".Trim());
        }
        if (allowed) outbox.Wake();
        log.LogInformation("Booking {Booking} in {Workspace} for contact {Contact} at {Start:u} by {By}; text: {Text}",
            booking.Id, ws.Slug, contact.Id, start, by, status);

        await AlertAsync(ws, $"📅 {ws.Name}: {title} booked{(voice ? " by the voice agent" : $" by {by}")} for " +
            $"{FullName(contact)}, {BookingRules.Speak(ws, start)}.", status, ct);
        var when = BookingRules.Speak(ws, start);
        var say = $"Booked: {Lower(title)} on {when}. " + (allowed
            ? $"A confirmation text is on its way to the number ending {phone[^3..]}."
            : status.StartsWith("Deferred", StringComparison.Ordinal)
                ? $"The confirmation text goes to the number ending {phone[^3..]} when texting hours open."
                : "The team will confirm it.");
        return new(true, say, booking, contact, status);
    }

    /// Cancels one of the caller's upcoming bookings: BookingId when given, else their only one.
    public async Task<BookingOutcome> CancelForCallerAsync(Workspace ws, string? rawPhone, Guid? bookingId, string? conversationId,
        CancellationToken ct)
    {
        var phone = PhoneNumbers.Normalize(rawPhone, ws.DefaultCountry);
        if (phone is null) return new(false, "I need the mobile number the booking was made with. Could you say it, with the area code?");
        if (await ContactByPhoneAsync(phone, ct) is not { } contact)
            return new(false, "I can't find a booking for that number. Could you check the number, or was it booked under another one?");
        var upcoming = await UpcomingAsync(contact.Id, ct);
        var pick = bookingId is { } id ? upcoming.FirstOrDefault(b => b.Id == id) : upcoming.Count == 1 ? upcoming[0] : null;
        if (pick is null)
            return new(false, upcoming.Count == 0
                ? "There's no upcoming booking for that number."
                : "There's more than one booking for that number: " +
                  string.Join("; ", upcoming.Select(b => $"{Lower(b.Title)} on {BookingRules.Speak(ws, b.StartsAt)}")) + ". Which one?");
        var tracked = await db.Bookings.SingleAsync(b => b.Id == pick.Id, ct);
        return await CancelAsync(ws, tracked, contact, BookingRules.VoiceBy, conversationId, ct);
    }

    public async Task<BookingOutcome> CancelAsync(Workspace ws, Booking booking, Contact contact, string by, string? conversationId,
        CancellationToken ct)
    {
        if (booking.Status == BookingStatus.Cancelled) return new(false, "That booking was already cancelled.");
        var voice = by == BookingRules.VoiceBy;
        var now = clock.GetUtcNow().UtcDateTime;
        booking.Status = BookingStatus.Cancelled;
        booking.CancelledAt = now;
        booking.CancelledBy = InboxText.Cut(by, 80);
        if (voice && contact.Phone is { } phone) await FileCallAsync(contact, phone, conversationId, now, ct);

        var (status, allowed) = booking.StartsAt > now
            ? await QueueTextAsync(ws, contact, BookingRules.CancelText(ws, contact.FirstName, booking.Title, booking.StartsAt), by, voice, now,
                _ => { }, ct)
            : ("Not sent: the booking time had passed.", false);
        await db.SaveChangesAsync(ct);
        if (allowed) outbox.Wake();
        log.LogInformation("Booking {Booking} in {Workspace} cancelled by {By}; text: {Text}", booking.Id, ws.Slug, by, status);
        var when = BookingRules.Speak(ws, booking.StartsAt);
        await AlertAsync(ws, $"📅 {ws.Name}: {booking.Title} for {FullName(contact)} on {when} cancelled" +
            $"{(voice ? " by the caller, with the voice agent" : $" by {by}")}.", status, ct);
        return new(true, $"Cancelled: {Lower(booking.Title)} on {when}." + (allowed ? " A text confirms it." : ""), booking, contact, status);
    }

    // ---- helpers ----

    private async Task<string> SuggestAsync(Workspace ws, CancellationToken ct)
    {
        var next = await FreeAsync(ws, null, null, 3, ct);
        return next.Count == 0 ? "The diary is full for the next three weeks." : $"The nearest free times are {BookingRules.SpeakList(next)}";
    }

    /// The voice call goes in the contact's call log once per ElevenLabs conversation: answered, by the voice agent.
    private async Task FileCallAsync(Contact contact, string phone, string? conversationId, DateTime now, CancellationToken ct)
    {
        var id = InboxText.CutOrNull(conversationId, 64);
        if (id is not null && (db.Calls.Local.Any(c => c.ExternalId == id)
                               || await db.Calls.IgnoreQueryFilters().AsNoTracking().AnyAsync(c => c.ExternalId == id, ct)))
            return;
        db.Calls.Add(new CallLog
        {
            ContactId = contact.Id, ExternalId = id, From = phone, To = "", Outcome = CallOutcome.Answered, At = now,
            Agent = BookingRules.VoiceBy,
        });
    }

    /// The confirmation (or cancellation) text, through the send check. A voice booking is the caller getting in touch, so
    /// it opens the reply window; texting hours still apply. A booking the team makes needs SMS consent on record.
    private async Task<(string Status, bool Allowed)> QueueTextAsync(Workspace ws, Contact contact, string body, string by, bool voice,
        DateTime now, Action<Guid> link, CancellationToken ct)
    {
        var lastIn = voice ? now : await consent.LastInboundAsync(contact.Id, ConsentChannel.Sms, ct);
        var (check, _, _) = await consent.CheckAsync(contact, ConsentChannel.Sms, now, ct, lastIn, liveWindow: false,
            inboundKind: voice ? "call" : null);
        var outbound = InboxService.NewOutbound(contact, ConsentChannel.Sms, body, null, by, check, now);
        db.Outbound.Add(outbound);
        await inbox.AttachAsync(outbound, contact, ct);
        link(outbound.Id);
        var status = InboxText.Cut(check.Verdict switch
        {
            SendVerdict.Allowed => "Queued: it leaves within a minute.",
            SendVerdict.Deferred => $"Deferred: {check.Reason}",
            _ => $"Blocked: {check.Reason}",
        }, 200);
        return (status, check.Verdict == SendVerdict.Allowed);
    }

    private async Task AlertAsync(Workspace ws, string line, string textStatus, CancellationToken ct)
    {
        var appBase = (config["Journeys:AppBaseUrl"] ?? "http://localhost:5174").TrimEnd('/');
        var result = await alerts.SendAsync($"{line}\nText: {textStatus}\n{appBase}/bookings", ct);
        log.LogInformation("Booking alert for {Workspace}: {Result}", ws.Slug, result.Summary);
    }

    private static (string First, string Last) Names(string? first, string? last)
    {
        var (f, l) = InboxText.SplitName($"{first} {last}".Trim());
        return (f, l);
    }

    /// The email when it looks like one and no other contact in the workspace has it (emails are unique per workspace).
    private async Task<string?> FreeEmailAsync(string? email, CancellationToken ct) =>
        ValidEmail(email) is { } e && !await db.Contacts.IgnoreQueryFilters().AnyAsync(c => c.WorkspaceId == access.WorkspaceId && c.Email == e, ct)
            ? e : null;

    private static string? ValidEmail(string? email)
    {
        var e = email?.Trim().ToLowerInvariant();
        return e is { Length: > 3 and <= 200 } && e.Contains('@') && e.IndexOf('.', e.IndexOf('@')) > 0 && !e.Contains(' ') ? e : null;
    }

    private static string FullName(Contact c) => $"{c.FirstName} {c.LastName}".Trim() is { Length: > 0 } n && n != "Unknown" ? n : c.Phone ?? "a caller";

    private static string Lower(string title) =>
        title.Length > 1 && char.IsUpper(title[0]) && !char.IsUpper(title[1]) ? char.ToLowerInvariant(title[0]) + title[1..] : title;
}
