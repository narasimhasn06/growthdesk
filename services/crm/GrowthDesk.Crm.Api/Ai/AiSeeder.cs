using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Ai;

/// Day 8 start-up step, once per workspace (AiSetUpAt): switches suggested replies on, gives the demo workspaces a house
/// style for them, and queues the latest customer message of every waiting thread, so the inbox shows AI labels at once.
/// With AI off those labels come from the keyword rules; "Analyse waiting threads" on the AI page asks again later.
public static class AiSeeder
{
    public static readonly Dictionary<string, string> DemoTones = new()
    {
        ["harbourline"] = "Warm, professional British English in short paragraphs. Offer a clear next step, such as a call " +
            "or a viewing slot for the team to confirm. Sign off as \"The Harbourline team\".",
        ["northpaw"] = "Friendly, upbeat American English in plain words, at most one exclamation mark. Never promise " +
            "delivery dates or stock: say the team will check the order and confirm. Sign off as \"The Northpaw crew\".",
        ["falcon"] = "Kind and reassuring, written for parents. Answer in the parent's language (Arabic or English). Keep it " +
            "brief and say the front desk or the coach will confirm details. Sign off as \"Falcon Sports Academy\".",
    };

    public static async Task UpgradeToDay8Async(IServiceProvider services)
    {
        List<Guid> pending;
        using (var scope = services.CreateScope())
            pending = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.AsNoTracking()
                .Where(w => w.AiSetUpAt == null).Select(w => w.Id).ToListAsync();

        foreach (var id in pending)
        {
            using var scope = services.CreateScope();
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<CrmDb>();
            var log = sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(AiSeeder));
            var ws = await db.Workspaces.SingleAsync(w => w.Id == id);
            sp.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);

            ws.AiSuggestReplies = true;
            if (ws.AiTone.Length == 0 && DemoTones.TryGetValue(ws.Slug, out var tone)) ws.AiTone = tone;
            ws.AiSetUpAt = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync();

            var queue = sp.GetRequiredService<MessageAiQueue>();
            var waiting = await sp.GetRequiredService<MessageAiService>().WaitingMessagesAsync(CancellationToken.None);
            var queued = waiting.Count(m => queue.TryAdd(new MessageAiJob(ws.Id, m)));
            log.LogInformation("Day 8 upgrade of {Workspace}: suggested replies on, house style {Tone}, {Queued} waiting threads queued for AI",
                ws.Slug, ws.AiTone.Length > 0 ? "set" : "empty", queued);
        }
    }
}
