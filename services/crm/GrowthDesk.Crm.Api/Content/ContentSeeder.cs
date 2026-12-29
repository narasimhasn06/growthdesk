using GrowthDesk.Crm.Api.Data;
using Microsoft.EntityFrameworkCore;

namespace GrowthDesk.Crm.Api.Content;

/// Day 33 start-up step, once per workspace (ContentSetUpAt): facts and a weekly rhythm for the three demo businesses. The facts are
/// those of the demo documents (services/agents/app/samples). No week is planned: that costs AI calls, and a person presses the button.
public static class ContentSeeder
{
    private sealed record Seed(string Facts, (DayOfWeek Day, int Hour, ContentChannel Channel, ContentFormat Format, string Language, string Theme)[] Slots);

    private static readonly Dictionary<string, Seed> Demo = new()
    {
        ["harbourline"] = new("""
            Harbourline Estates sells and lets homes and has its own mortgage adviser.
            A valuation is free, takes about an hour at the property and has no obligation to sell with us. You get it in writing within two working days. We book valuations Monday to Saturday between 9am and 5pm.
            Viewings are accompanied by one of our team. Evening viewings are possible on Tuesdays and Thursdays until 7pm.
            Selling: the fee includes photographs, a floor plan, listing on the main property portals and accompanied viewings. There is nothing to pay until completion.
            We pass every offer to the seller the same working day.
            Renting: there is no application fee. Repairs are reported through the tenant portal or by calling the office.
            A first meeting with our mortgage adviser is free.
            """,
            [
                (DayOfWeek.Monday, 9, ContentChannel.LinkedIn, ContentFormat.Post, "en", "A question sellers often ask, answered plainly"),
                (DayOfWeek.Wednesday, 12, ContentChannel.Instagram, ContentFormat.Video, "en", "Getting a home ready for photos and viewings"),
                (DayOfWeek.Thursday, 17, ContentChannel.Facebook, ContentFormat.Post, "en", "Everyday help for tenants and people who want to rent"),
                (DayOfWeek.Saturday, 10, ContentChannel.Instagram, ContentFormat.Post, "en", "What happens at a free valuation"),
            ]),
        ["northpaw"] = new("""
            Northpaw Treats makes dog treats and sells them in its online shop.
            All treats are grain-free and made without artificial colours or preservatives. The full ingredient list is on the back of every bag.
            Keep the bag sealed in a cool, dry place and use it within six weeks of opening. The best-before date and the lot number are printed under the seal.
            Treats are a snack, not a meal. The feeding guide by weight is on the bag. Puppies under 12 weeks should not have them.
            Unopened treats can be returned within 30 days of delivery.
            Puppy Training Club is an eight-week online course.
            Treat Tasters' Circle is a one-time membership: members try new flavours first and vote on the next recipe.
            """,
            [
                (DayOfWeek.Monday, 9, ContentChannel.Instagram, ContentFormat.Post, "en", "Storing and giving treats the right way"),
                (DayOfWeek.Wednesday, 17, ContentChannel.YouTube, ContentFormat.Video, "en", "One simple trick to teach a dog with treats"),
                (DayOfWeek.Friday, 12, ContentChannel.Instagram, ContentFormat.Video, "en", "What is printed on the bag: ingredients, dates and the feeding guide"),
                (DayOfWeek.Sunday, 11, ContentChannel.Facebook, ContentFormat.Post, "en", "A question for dog owners that invites answers"),
            ]),
        ["falcon"] = new("""
            Falcon Sports Academy trains young football players in age groups from U8 to U18.
            A term is 12 weeks with two sessions a week. Training runs Saturday to Thursday; there are no sessions on Fridays or public holidays.
            The first trial session is free. Brothers and sisters get 10% off.
            Players bring their own boots, shin pads and water bottle. Please arrive 10 minutes early.
            From June to September sessions move indoors.
            Every coach is first-aid trained.
            A player can make up two missed sessions a term, in any group of the same age.
            """,
            [
                (DayOfWeek.Sunday, 17, ContentChannel.Instagram, ContentFormat.Post, "ar", "What to pack and how to get ready for training"),
                (DayOfWeek.Tuesday, 17, ContentChannel.Instagram, ContentFormat.Video, "en", "One simple ball drill to try at home"),
                (DayOfWeek.Wednesday, 18, ContentChannel.Facebook, ContentFormat.Video, "ar", "A child's first trial session, step by step"),
                (DayOfWeek.Saturday, 10, ContentChannel.Facebook, ContentFormat.Post, "en", "How parents can support a young player"),
            ]),
    };

    public static async Task UpgradeToDay33Async(IServiceProvider services)
    {
        List<Guid> pending;
        using (var scope = services.CreateScope())
            pending = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.AsNoTracking().Where(w => w.ContentSetUpAt == null).Select(w => w.Id).ToListAsync();
        foreach (var id in pending)
        {
            using var scope = services.CreateScope();
            var sp = scope.ServiceProvider;
            var db = sp.GetRequiredService<CrmDb>();
            var ws = await db.Workspaces.SingleAsync(w => w.Id == id);
            sp.GetRequiredService<WorkspaceAccess>().Set(ws, null, MemberRole.Manager);
            if (Demo.TryGetValue(ws.Slug, out var seed))
            {
                if (ws.ContentFacts.Length == 0) ws.ContentFacts = seed.Facts.ReplaceLineEndings("\n").Trim();
                if (!await db.ContentSlots.AnyAsync())
                    db.ContentSlots.AddRange(seed.Slots.Select(s => new ContentSlot { Day = (int)s.Day, Hour = s.Hour, Channel = s.Channel, Format = s.Format, Language = s.Language, Theme = s.Theme }));
            }
            ws.ContentSetUpAt = sp.GetRequiredService<TimeProvider>().GetUtcNow().UtcDateTime;
            await db.SaveChangesAsync();
            sp.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(ContentSeeder)).LogInformation("Day 33 set-up for {Workspace}: {Slots} content slots", ws.Slug, seed?.Slots.Length ?? 0);
        }
    }
}
