using System.Text.Json;
using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.ClientPacks;

/// Day 37 start-up step, once per workspace (ClientPacksSetUpAt): one invented client in each demo business, so that a visitor has a pack to read.
public static class ClientPackSeeder
{
    private sealed record Demo(string Client, Dictionary<string, string> Answers, decimal Hours, decimal HourUsd, string Stack, string Why, (string Item, string Note)[] Done);

    private static readonly Dictionary<string, Demo> Demos = new()
    {
        ["harbourline"] = new("Maple & Rowe Lettings (invented)", new()
        {
            ["business"] = "Lettings for about 180 flats, for landlords and tenants in one town.", ["country"] = "GB", ["people"] = "6",
            ["goal"] = "Every enquiry gets an answer within ten minutes, also in the evening.", ["success"] = "Share of enquiries that end in a viewing. Today it is about one in five.",
            ["crm"] = "replace", ["tools"] = "An old lettings program and a shared mailbox.", ["slow"] = "Copying enquiries from the portals into the program.",
            ["lost"] = "Messages that arrive after six in the evening.", ["needs"] = "capture,followup,inbox,whatsapp,sms,email,aireplies,reports", ["languages"] = "English",
            ["approval"] = "all", ["runs"] = "900", ["steps"] = "4", ["emails"] = "3000", ["sms"] = "400", ["waTemplates"] = "600", ["waMarketing"] = "0", ["waReplies"] = "800",
            ["voiceMinutes"] = "0", ["aiMessages"] = "2500", ["hosting"] = "own", ["sensitive"] = "Proof of income from tenants. UK GDPR applies.", ["consent"] = "partly",
            ["keeper"] = "freelancer", ["budget"] = "250", ["deadline"] = "Before the summer moving season.", ["decider"] = "The two partners together.",
        }, 90, 25, CostRules.Own, "The data has to stay on their own accounts, and they want to read every AI reply first.",
            [("accounts", "Server, database, web hosting, Brevo and Twilio"), ("domain", "At their own registrar, DNS at Cloudflare")]),
        ["northpaw"] = new("Fern & Fetch Pet Supplies (invented)", new()
        {
            ["business"] = "Leads and collars, sold in an online shop.", ["country"] = "US", ["people"] = "2", ["goal"] = "New orders and reviews are followed up without anybody thinking of it.",
            ["success"] = "Repeat orders within 60 days.", ["crm"] = "keep", ["tools"] = "Shopify and a newsletter tool.", ["slow"] = "Copying orders into a sheet.", ["lost"] = "Questions in the shop's contact form.",
            ["needs"] = "capture,followup,email", ["languages"] = "English", ["approval"] = "all", ["runs"] = "350", ["steps"] = "2", ["emails"] = "2500", ["sms"] = "0", ["waTemplates"] = "0",
            ["waMarketing"] = "0", ["waReplies"] = "0", ["voiceMinutes"] = "0", ["aiMessages"] = "0", ["hosting"] = "any", ["sensitive"] = "No.", ["consent"] = "yes", ["keeper"] = "nobody",
            ["budget"] = "60", ["deadline"] = "None.", ["decider"] = "The owner.",
        }, 14, 25, CostRules.Make, "Cheap, visual, and the owner can change a step herself.", [("accounts", "Make and Brevo")]),
        ["falcon"] = new("Pearl Swim Club (invented)", new()
        {
            ["business"] = "Swimming lessons for children, in four pools.", ["country"] = "AE", ["people"] = "8", ["goal"] = "Parents register and renew by WhatsApp, in Arabic or English.",
            ["success"] = "Renewals without a phone call.", ["crm"] = "none", ["tools"] = "WhatsApp on the coach's phone and a spreadsheet.", ["slow"] = "Reminding parents about renewals.",
            ["lost"] = "Chats on private phones.", ["needs"] = "capture,followup,inbox,whatsapp,payments", ["languages"] = "Arabic and English", ["approval"] = "some", ["runs"] = "1200", ["steps"] = "3",
            ["emails"] = "0", ["sms"] = "0", ["waTemplates"] = "1500", ["waMarketing"] = "300", ["waReplies"] = "1800", ["voiceMinutes"] = "0", ["aiMessages"] = "0", ["hosting"] = "any",
            ["sensitive"] = "Data about children.", ["consent"] = "no", ["keeper"] = "someone", ["budget"] = "250",
        }, 45, 25, "", "", []),
    };

    public static async Task UpgradeToDay37Async(IServiceProvider services)
    {
        List<Guid> pending;
        using (var scope = services.CreateScope())
            pending = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.AsNoTracking().Where(w => w.ClientPacksSetUpAt == null).Select(w => w.Id).ToListAsync();
        foreach (var id in pending)
        {
            using var scope = services.CreateScope();
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<CrmDb>();
            var ws = await db.Workspaces.SingleAsync(w => w.Id == id);
            sp.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
            var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            if (Demos.TryGetValue(ws.Slug, out var d) && !await db.ClientPacks.AnyAsync())
            {
                const string by = "Demo data";
                var chosen = d.Stack.Length > 0;
                var pack = new ClientPack
                {
                    Client = d.Client, Answers = JsonSerializer.Serialize(d.Answers), Hours = d.Hours, HourUsd = d.HourUsd, Stack = d.Stack, StackWhy = chosen ? d.Why : null,
                    StackBy = chosen ? by : null, StackAt = chosen ? now : null, Sample = true, CreatedAt = now, CreatedBy = by, UpdatedAt = now, UpdatedBy = by,
                };
                db.ClientPacks.Add(pack);
                db.ClientPackTicks.AddRange(d.Done.Select(x => new ClientPackTick { PackId = pack.Id, Item = x.Item, Note = x.Note, At = now, By = by }));
            }
            ws.ClientPacksSetUpAt = now;
            await db.SaveChangesAsync();
        }
    }
}
