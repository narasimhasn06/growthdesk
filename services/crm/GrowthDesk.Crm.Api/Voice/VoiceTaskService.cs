using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Inbox;
using GrowthDesk.Crm.Api.Texter;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace GrowthDesk.Crm.Api.Voice;

/// A voice note as the Messaging service hands it over.
public sealed record VoiceNote(string? ExternalId, string? FileId, string? MimeType, int Seconds, string? By, DateTime? At);

/// Day 32: saves a voice note from the team's chat, and works it off: fetch, listen, make the task, answer. Each step's result
/// is saved before the next one starts, so a repeated try doesn't listen twice or make a second task. The caller sets the workspace.
public sealed class VoiceTaskService(CrmDb db, IVoiceFiles files, VoiceReader reader, ITaskBoard board, ITeamAlerts alerts, TimeProvider clock,
    ILogger<VoiceTaskService> log)
{
    /// False when Telegram sent it before.
    public async Task<bool> SaveAsync(VoiceNote n, CancellationToken ct)
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var id = InboxText.Cut(n.ExternalId!, 80);
        if (await db.VoiceTasks.AnyAsync(v => v.ExternalId == id, ct)) return false;
        db.VoiceTasks.Add(new VoiceTask
        {
            ExternalId = id, FileId = n.FileId!, MimeType = InboxText.CutOrNull(n.MimeType, 60) ?? "audio/ogg", Seconds = n.Seconds,
            By = InboxText.CutOrNull(n.By, 80) ?? "The team", SpokenAt = n.At is { } at ? DateTime.SpecifyKind(at, DateTimeKind.Utc) : now,
        });
        try
        {
            await db.SaveChangesAsync(ct);
            return true;
        }
        catch (DbUpdateException ex) when (ex.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation })
        {
            db.ChangeTracker.Clear();
            return false;
        }
    }

    public async Task<int> WorkAsync(Workspace ws, CancellationToken ct)
    {
        var stale = clock.GetUtcNow().UtcDateTime - VoiceRules.Lease;
        // a note whose last try was cut off is taken once more, only to say that it failed
        var due = await db.VoiceTasks.AsNoTracking()
            .Where(v => v.Status == VoiceTaskStatus.Waiting || (v.Status == VoiceTaskStatus.Working && v.ClaimedAt <= stale))
            .OrderBy(v => v.SpokenAt).Take(10).Select(v => new { v.Id, v.Attempts }).ToListAsync(ct);
        var done = 0;
        foreach (var d in due)
        {
            var now = clock.GetUtcNow().UtcDateTime;
            var claimed = await db.VoiceTasks.Where(v => v.Id == d.Id && v.Attempts == d.Attempts
                    && (v.Status == VoiceTaskStatus.Waiting || (v.Status == VoiceTaskStatus.Working && v.ClaimedAt <= stale)))
                .ExecuteUpdateAsync(u => u.SetProperty(v => v.Status, VoiceTaskStatus.Working).SetProperty(v => v.Attempts, v => v.Attempts + 1)
                    .SetProperty(v => v.ClaimedAt, now), ct);
            if (claimed == 0) continue;   // another copy of the service has it
            db.ChangeTracker.Clear();
            await TryAsync(ws, await db.VoiceTasks.SingleAsync(v => v.Id == d.Id, ct), ct);
            done++;
        }
        return done;
    }

    private async Task TryAsync(Workspace ws, VoiceTask v, CancellationToken ct)
    {
        try
        {
            if (v.Attempts > VoiceRules.MaxTries) throw new VoiceException("It was cut off three times.", again: false);
            if (v.Seconds > VoiceRules.MaxSeconds)
            {
                await FinishAsync(ws, v, VoiceTaskStatus.NoTask, $"It is longer than {VoiceRules.MaxSeconds / 60} minutes. Please keep it shorter.", ct);
                return;
            }
            if (v.Title is null)
            {
                var spokenOn = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(v.SpokenAt, BookingRules.Zone(ws)));
                var heard = await reader.ListenAsync(ws.Name, await files.GetAsync(v.FileId, ct), v.MimeType, spokenOn, ct);
                (v.Transcript, v.Title, v.Details, v.DueOn, v.Note) = (heard.Transcript, heard.Title, heard.Details, heard.DueOn, heard.Note);
                if (heard.Title is null)
                {
                    await FinishAsync(ws, v, VoiceTaskStatus.NoTask, heard.Transcript.Length == 0 ? "I couldn't make out any words." : "I heard nothing that has to be done.", ct);
                    return;
                }
                await db.SaveChangesAsync(CancellationToken.None);
            }
            if (v.AsanaId is null)
            {
                var made = (v.Attempts > 1 ? await board.FindAsync(VoiceRules.Reference(v), v.SpokenAt.AddMinutes(-5), ct) : null)
                    ?? await board.CreateAsync(v.Title!, VoiceRules.TaskNotes(v), v.DueOn, ct);
                (v.AsanaId, v.AsanaUrl) = (made.Id, InboxText.CutOrNull(made.Url, 300));
                await db.SaveChangesAsync(CancellationToken.None);
            }
            await FinishAsync(ws, v, VoiceTaskStatus.Done, v.Note, ct);
        }
        catch (VoiceException ex)
        {
            log.LogWarning("Voice note {Id} in {Workspace}, try {Try}: {Reason}", v.Id, ws.Slug, v.Attempts, ex.Message);
            if (!ex.Again || v.Attempts >= VoiceRules.MaxTries) await FinishAsync(ws, v, VoiceTaskStatus.Failed, ex.Message, ct);
            else await db.SaveChangesAsync(CancellationToken.None);   // stays Working: taken again once the lease is over
        }
    }

    /// The state is saved first: the answer may be missed in a crash, but is never given twice.
    private async Task FinishAsync(Workspace ws, VoiceTask v, VoiceTaskStatus status, string? note, CancellationToken ct)
    {
        (v.Status, v.Note, v.FinishedAt) = (status, InboxText.CutOrNull(note, 300), clock.GetUtcNow().UtcDateTime);
        await db.SaveChangesAsync(CancellationToken.None);
        var result = await alerts.SendAsync(VoiceRules.Reply(v), ct);
        log.LogInformation("Voice note {Id} in {Workspace}: {Status}; answer {Result}", v.Id, ws.Slug, status, result.Summary);
    }
}
