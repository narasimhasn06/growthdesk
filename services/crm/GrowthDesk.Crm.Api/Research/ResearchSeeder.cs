using GrowthDesk.Crm.Api.Bookings;
using GrowthDesk.Crm.Api.Content;
using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Research;

/// Day 35 start-up step, once per workspace (ResearchSetUpAt): the invented competitors of the three demo businesses, with what their pages
/// said last week, so that the first summary has something to compare. Nothing is read over the network and no AI is asked.
public static class ResearchSeeder
{
    private static readonly Dictionary<string, (string Name, string[] Pages)[]> Demo = new()
    {
        ["northpaw"] = [("Biscuit & Bark", ["https://biscuit-and-bark.example/", "https://biscuit-and-bark.example/subscriptions"]), ("Muddy Paws Pantry", ["https://muddy-paws-pantry.example/"])],
        ["harbourline"] = [("Copperfield Homes", ["https://copperfield-homes.example/", "https://copperfield-homes.example/landlords"]), ("Quayside Property", ["https://quayside-property.example/"])],
        ["falcon"] = [("Blue Kite Football School", ["https://blue-kite-football.example/"])],
    };

    public static async Task UpgradeToDay35Async(IServiceProvider services)
    {
        List<Guid> pending;
        using (var scope = services.CreateScope())
            pending = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.AsNoTracking().Where(w => w.ResearchSetUpAt == null).Select(w => w.Id).ToListAsync();
        foreach (var id in pending)
        {
            using var scope = services.CreateScope();
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<CrmDb>();
            var ws = await db.Workspaces.SingleAsync(w => w.Id == id);
            sp.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
            var now = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            if (Demo.TryGetValue(ws.Slug, out var rivals) && !await db.Rivals.AnyAsync())
            {
                var lastWeek = ContentRules.Monday(BookingRules.Today(ws, now)).AddDays(-7);
                foreach (var (name, pages) in rivals)
                {
                    var r = new Rival { Name = name, Pages = RivalRules.Save<string>(pages), CreatedAt = now, AddedBy = "Demo data" };
                    db.Rivals.Add(r);
                    db.RivalReadings.AddRange(pages.Select(p => new RivalReading { RivalId = r.Id, Url = p, Week = lastWeek, At = now, Lines = RivalRules.Save(RivalRules.Lines(HtmlPage.Parse(DemoSites.Get(new Uri(p), lastWeek).Body))) }));
                }
                if (ws.Slug == "harbourline") db.SeoSites.Add(new() { Address = $"https://{DemoSites.Harbourline}/", Status = ResearchStatus.Ready, CreatedAt = now, AddedBy = "Demo data" });
            }
            ws.ResearchSetUpAt = now;
            await db.SaveChangesAsync();
        }
    }
}
