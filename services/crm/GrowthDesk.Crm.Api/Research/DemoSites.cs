using GrowthDesk.Crm.Api.Content;

namespace GrowthDesk.Crm.Api.Research;

/// Day 35: the websites of the demo. The three businesses are invented, so their competitors are too; .example can never be a real address.
/// The pages are made here and nothing goes over the network. What a competitor offers changes with the week, so there is always something to
/// report. Harbourline's own site has mistakes on purpose.
public static class DemoSites
{
    private sealed record Shop(string Name, string Trade, (string Path, string Title, string[] Always, string[][] Weekly)[] Pages);

    private static readonly Dictionary<string, Shop> Shops = new(StringComparer.OrdinalIgnoreCase)
    {
        ["biscuit-and-bark.example"] = new("Biscuit & Bark", "Dog biscuits, baked in small batches",
        [
            ("/", "Biscuit & Bark: dog biscuits baked in small batches",
                ["We bake every batch by hand and send it out on the same day.", "Delivery is £3.50 on orders under £25."],
                [["New this week: salmon and sweet potato bites, £6.50 a bag."], ["Buy two bags of any flavour and get the third at half price."],
                 ["Free delivery on every order this week, with no minimum."], ["Our puppy box is back: four small bags for £14."], ["The birthday biscuit can now carry your dog's name, for £2 extra."]]),
            ("/subscriptions", "Biscuit subscriptions | Biscuit & Bark",
                ["A new bag every month. Pause or stop at any time."],
                [["Monthly box: £12."], ["Monthly box: £11 for the first three months, then £12."], ["Monthly box: £12.", "You can now choose the flavours of your box yourself."],
                 ["Monthly box: £13.50."], ["Monthly box: £12.50.", "Refer a friend and both of you get a free bag."]]),
        ]),
        ["muddy-paws-pantry.example"] = new("Muddy Paws Pantry", "Natural chews and treats",
        [
            ("/", "Muddy Paws Pantry | natural chews and treats",
                ["Single-ingredient chews from British farms.", "Returns are free within 60 days."],
                [["We now sell in 40 garden centres."], ["Taster pack: five chews for £5."], ["We now sell in 45 garden centres."], ["The loyalty card is here: every tenth bag is free."], ["Taster pack: five chews for £4."]]),
        ]),
        ["copperfield-homes.example"] = new("Copperfield Homes", "Estate and letting agents",
        [
            ("/", "Copperfield Homes, estate and letting agents",
                ["Our offices are open Monday to Friday, 9am to 5.30pm.", "Every sale has one named contact."],
                [["Online valuations in 60 seconds."], ["Sell with us in January and pay no photography fee."], ["We are now open on Saturdays until 2pm."], ["Video viewings are now included with every sale."], ["Our sale fee is now 1.1% plus VAT."]]),
            ("/landlords", "For landlords | Copperfield Homes",
                ["We manage more than 300 homes."],
                [["Full management: 11% of the rent."], ["Full management: 10% of the rent for the first year."], ["Rent guarantee insurance is now part of full management."], ["Full management: 11% of the rent.", "Inspection reports now come with photos."], ["Full management: 12% of the rent."]]),
        ]),
        ["quayside-property.example"] = new("Quayside Property", "Homes by the water",
        [
            ("/", "Quayside Property: homes by the water",
                ["We sell flats and houses along the harbour.", "Accompanied viewings seven days a week."],
                [["No sale, no fee."], ["Free floor plans for every seller."], ["Evening viewings until 8pm, Monday to Thursday."], ["We have a new office on the harbour front."], ["No sale, no fee.", "Drone photos are included for houses."]]),
        ]),
        ["blue-kite-football.example"] = new("Blue Kite Football School", "Football for ages 5 to 16",
        [
            ("/", "Blue Kite Football School",
                ["Small groups with at most 12 players.", "Coaches speak Arabic and English."],
                [["Term fee: AED 1,450."], ["Register before the term starts and the kit is free."], ["Girls-only sessions now run on Tuesdays."], ["Term fee: AED 1,390."], ["Goalkeeper training is new on Thursdays."]]),
        ]),
    };

    public const string Harbourline = "harbourline-estates.example";

    public static bool Has(string host) => Shops.ContainsKey(host) || host.Equals(Harbourline, StringComparison.OrdinalIgnoreCase);

    public static PageAnswer Get(Uri url, DateOnly day)
    {
        var path = url.AbsolutePath.Length > 1 ? url.AbsolutePath.TrimEnd('/') : "/";
        var body = Shops.TryGetValue(url.Host, out var shop) ? Page(shop, path, day) : Own(path);
        return body is null ? new(url, 404, "<html><title>Not found</title><body>Not found</body></html>") : new(url, 200, body, Milliseconds: 40);
    }

    private static string? Page(Shop shop, string path, DateOnly day)
    {
        var page = shop.Pages.FirstOrDefault(p => p.Path == path);
        if (page.Path is null) return null;
        var week = ContentRules.Monday(day).DayNumber / 7;
        var lines = page.Always.Concat(page.Weekly[week % page.Weekly.Length]).Select(l => $"<p>{E(l)}</p>");
        return $"<!doctype html><html lang=\"en\"><head><title>{E(page.Title)}</title></head><body><h1>{E(shop.Name)}</h1><h2>{E(shop.Trade)}</h2>{string.Concat(lines)}</body></html>";
    }

    private static string E(string s) => System.Net.WebUtility.HtmlEncode(s);

    /// Harbourline's website. The facts are those of the demo documents; the mistakes are for the website check to find.
    private static string? Own(string path) => path switch
    {
        "/robots.txt" => "User-agent: *\nDisallow: /office\n",
        "/" => Html("Home", "<meta name=\"viewport\" content=\"width=device-width\"><meta name=\"description\" content=\"Harbourline Estates sells and lets homes and has its own mortgage adviser. Book a free valuation, Monday to Saturday.\">",
            "<h1>Harbourline Estates</h1><img src=\"/img/harbour.jpg\"><img src=\"/img/team.jpg\"><p>Harbourline Estates sells and lets homes and has its own mortgage adviser.</p>" +
            "<p>A valuation is free, takes about an hour at the property and has no obligation to sell with us. You get it in writing within two working days. We book valuations Monday to Saturday between 9am and 5pm.</p>" +
            "<p>Viewings are accompanied by one of our team. Evening viewings are possible on Tuesdays and Thursdays until 7pm.</p>" +
            "<p>We pass every offer to the seller the same working day. A first meeting with our mortgage adviser is free. Call the office, send us a message, or come in and talk to us about the home you want to sell, let, buy or rent.</p>"),
        "/selling" => Html("Selling your home with Harbourline Estates: valuations, photographs, floor plans and viewings", "<meta name=\"viewport\" content=\"width=device-width\">",
            "<h1>Selling your home</h1><p>The fee includes photographs, a floor plan, listing on the main property portals and accompanied viewings. There is nothing to pay until completion.</p>" +
            "<p>It starts with a free valuation. It takes about an hour at the property and has no obligation to sell with us. You get it in writing within two working days.</p>" +
            "<p>When you are ready, we take the photographs, draw the floor plan and put your home on the portals. One of our team comes along to every viewing, and evening viewings are possible on Tuesdays and Thursdays until 7pm.</p>" +
            "<p>We pass every offer to you the same working day, and you decide which one to accept. We stay with you until the keys change hands.</p>"),
        "/renting" => Html("Harbourline Estates", "<meta name=\"viewport\" content=\"width=device-width\"><meta name=\"robots\" content=\"noindex\"><meta name=\"description\" content=\"Homes to rent.\">",
            "<h1>Renting</h1><p>There is no application fee. Repairs are reported through the tenant portal or by calling the office.</p>"),
        "/mortgages" => Html("Harbourline Estates", "<meta name=\"description\" content=\"Homes to rent.\">",
            "<h2>Mortgage advice</h2><p>A first meeting with our mortgage adviser is free.</p>"),
        "/contact" => Html("Harbourline Estates", "<meta name=\"viewport\" content=\"width=device-width\"><meta name=\"description\" content=\"How to reach the Harbourline Estates office: call, write, or come in and talk to our team.\">",
            "<h1>Contact</h1><p>Call the office, send us a message, or come in.</p>"),
        _ => null,
    };

    private static string Html(string title, string head, string body) =>
        $"<!doctype html><html lang=\"en-GB\"><head><title>{title}</title>{head}</head><body><nav><a href=\"/\">Home</a> <a href=\"/selling\">Selling</a> <a href=\"/renting\">Renting</a> " +
        $"<a href=\"/mortgages\">Mortgages</a> <a href=\"/news\">News</a> <a href=\"/contact\">Contact</a></nav>{body}</body></html>";
}
