using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Bookings;

/// Day 13 start-up step, once per workspace (VoiceSetUpAt). Harbourline Estates gets the voice booking agent: hour-long
/// property valuations, Monday to Saturday, 9am to 5pm, two hours' notice, and the ElevenLabs agent ID from
/// ElevenLabs:HarbourlineAgentId when it is set (switched on only then). With demo data, its diary gets three bookings
/// for demo contacts in the coming days, so the calendar isn't empty. Northpaw (calls) and Falcon (trial classes)
/// get a booking name and stay off.
public static class BookingSeeder
{
    private static readonly Dictionary<string, (string Title, int Minutes, int Days)> Diaries = new()
    {
        ["harbourline"] = ("Property valuation", 60, BookingRules.DaysMask([1, 2, 3, 4, 5, 6])),
        ["northpaw"] = ("Wholesale call", 30, BookingRules.DaysMask([1, 2, 3, 4, 5])),
        ["falcon"] = ("Trial class", 60, BookingRules.DaysMask([0, 1, 2, 3, 4, 6])),   // Sunday to Thursday, and Saturday
    };

    private static readonly string[] DemoNotes =
    [
        "14 Quay Street. Three-bed terrace, thinking of selling in the spring.",
        "Flat 6, Anchor Court. Two-bed flat, wants a rental valuation.",
        "The Old Forge, Mill Lane. Detached house, also asked about mortgages.",
    ];

    public static async Task UpgradeToDay13Async(IServiceProvider services, IConfiguration config)
    {
        using var scope = services.CreateScope();
        var sp = scope.ServiceProvider;
        var db = sp.GetRequiredService<CrmDb>();
        var access = sp.GetRequiredService<WorkspaceAccess>();
        var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(BookingSeeder));
        var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
        var demo = string.Equals(config["Seed:DemoData"], "true", StringComparison.OrdinalIgnoreCase);
        var agentId = config["ElevenLabs:HarbourlineAgentId"]?.Trim() ?? "";

        var pending = await db.Workspaces.Where(w => w.VoiceSetUpAt == null).ToListAsync();
        foreach (var ws in pending)
        {
            if (Diaries.TryGetValue(ws.Slug, out var diary))
                (ws.BookingTitle, ws.BookingMinutes, ws.BookingDays) = diary;
            if (ws.Slug == "harbourline" && agentId.StartsWith("agent_", StringComparison.Ordinal)
                && !await db.Workspaces.AnyAsync(w => w.VoiceAgentId == agentId))
            {
                ws.VoiceAgentId = agentId;
                ws.VoiceEnabled = true;
            }
            ws.VoiceSetUpAt = now;
            await db.SaveChangesAsync();
            log.LogInformation("Day 13 set-up for {Workspace}: {Title}, voice agent {State}", ws.Slug, BookingRules.Title(ws),
                ws.VoiceEnabled ? "on" : "off");

            if (demo && ws.Slug == "harbourline") await DemoDiaryAsync(db, access, ws, now);
        }
    }

    private static async Task DemoDiaryAsync(CrmDb db, WorkspaceAccess access, Workspace ws, DateTime now)
    {
        access.Set(ws, null, MemberRole.Manager);
        if (await db.Bookings.AnyAsync()) return;
        var contacts = await db.Contacts.Where(c => c.Phone != null && c.OptedOutAt == null).OrderBy(c => c.CreatedAt).Take(3).ToListAsync();
        var free = BookingRules.Free(ws, now, [], null, null, 40);
        for (var i = 0; i < contacts.Count && i * 9 + 3 < free.Count; i++)
            db.Bookings.Add(new Booking
            {
                ContactId = contacts[i].Id, Title = BookingRules.Title(ws), StartsAt = free[i * 9 + 3].StartUtc, Minutes = ws.BookingMinutes,
                Status = BookingStatus.Booked, By = i == 1 ? "Ava Admin" : BookingRules.VoiceBy, Notes = DemoNotes[i], CreatedAt = now,
            });
        await db.SaveChangesAsync();
    }
}
