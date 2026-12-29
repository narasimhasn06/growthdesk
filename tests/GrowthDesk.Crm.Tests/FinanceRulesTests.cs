using System.Net;
using System.Text;
using GrowthDesk.Crm.Api.Finance;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;

namespace GrowthDesk.Crm.Tests;

/// Day 32, without a database: which week, what is counted, what is written, and how Zoho Books is read.
public sealed class FinanceRulesTests
{
    private static readonly DateOnly Monday = new(2026, 12, 28), Week = new(2026, 12, 21);

    internal static readonly BooksData Books = new("Harbourline Estates (test)", "GBP",
        [
            new("1", "INV-1", "Omar Haddad", new(2026, 12, 21), new(2027, 1, 4), 1200m, 1200m), new("2", "INV-2", "Nina Brooks", new(2026, 12, 27), new(2026, 12, 27), 300.50m, 0m),
            new("3", "INV-3", "Nina Brooks", new(2026, 12, 20), new(2026, 12, 23), 450m, 450m),
        ],
        [new(new(2026, 12, 22), 900m), new(new(2026, 12, 27), 300.50m), new(new(2026, 12, 14), 100m), new(new(2026, 12, 28), 5000m)],
        [new(new(2026, 12, 21), "Advertising", 80m), new(new(2026, 12, 23), "Rent", 600m), new(new(2026, 12, 24), "Advertising", 45.25m), new(new(2026, 12, 20), "Travel", 30m)],
        [
            new("1", "INV-1", "Omar Haddad", new(2026, 12, 21), new(2027, 1, 4), 1200m, 1200m), new("3", "INV-3", "Nina Brooks", new(2026, 12, 20), new(2026, 12, 23), 450m, 450m),
            new("0", "INV-0", "Priya Shah", new(2026, 11, 1), new(2026, 11, 28), 900m, 250m), new("4", "INV-4", "Due today", new(2026, 12, 1), Monday, 10m, 10m),
            new("5", "INV-5", "No due date", new(2026, 12, 1), null, 5m, 5m),
        ]);

    [Theory]
    [InlineData("2026-12-28", "2026-12-21")]   // Monday: the week that ended yesterday
    [InlineData("2027-01-03", "2026-12-21")]   // Sunday: this week isn't over
    [InlineData("2027-01-04", "2026-12-28")]
    public void The_report_is_about_the_last_whole_week(string today, string week) =>
        Assert.Equal(DateOnly.Parse(week), FinanceRules.LastWeek(DateOnly.Parse(today)));

    [Theory]
    [InlineData(28, 7, false)]
    [InlineData(28, 8, true)]
    [InlineData(28, 23, true)]    // late is better than never
    [InlineData(29, 8, false)]
    public void It_is_due_on_its_day_from_its_hour(int day, int hour, bool due) =>
        Assert.Equal(due, FinanceRules.IsDue(new DateTime(2026, 12, day, hour, 30, 0), 1, 8));

    [Fact]
    public void Each_amount_is_counted_in_its_own_week()
    {
        var f = FinanceRules.Count("Harbourline Estates", Books, Week, Monday);
        Assert.Equal(new WeekMoney(2, 1500.50m, 2, 1200.50m, 3, 725.25m), f.Week);
        Assert.Equal(new WeekMoney(1, 450m, 1, 100m, 1, 30m), f.Before);
        Assert.Equal([("Rent", 600m), ("Advertising", 125.25m)], f.TopSpending);
        Assert.Equal([("INV-0", 30), ("INV-3", 5)], f.Overdue.Select(i => (i.Number, i.Days)));   // due today isn't late
        Assert.Equal(["INV-4", "INV-1"], f.DueSoon.Select(i => i.Number));
        Assert.Equal((5, 1915m, 700m), (f.OpenCount, f.OpenTotal, f.OverdueTotal));
    }

    [Fact]
    public void The_email_has_the_names_and_telegram_only_totals()
    {
        var f = FinanceRules.Count("Harbourline Estates", Books, Week, Monday);
        var opening = FinanceRules.Opening(f);
        Assert.Equal("GBP 1,200.50 came in and GBP 725.25 went out last week: GBP 475.25 more in than out. 2 invoices are overdue, GBP 700.00 in all, the oldest by 30 days. " +
            "GBP 1,210.00 falls due in the next 7 days.", opening);
        var mail = FinanceRules.EmailBody(f, opening, "https://app.test");
        Assert.Contains("LAST WEEK, 21 TO 27 DECEMBER 2026\n- Invoiced: GBP 1,500.50 (2 invoices); the week before GBP 450.00\n", mail);
        Assert.Contains("- Priya Shah, INV-0: GBP 250.00, 30 days late\n", mail);
        Assert.Contains("- Omar Haddad, INV-1: GBP 1,200.00, due Monday 4 January\n", mail);
        var telegram = FinanceRules.TelegramText(f, opening, "https://app.test");
        Assert.StartsWith("💰 Harbourline Estates, week of 21 to 27 December 2026\nGBP 1,200.50 came in", telegram);
        foreach (var name in new[] { "Omar", "Nina", "Priya", "INV-" }) Assert.DoesNotContain(name, telegram);
    }

    [Fact]
    public void Empty_books_and_a_single_late_invoice_read_well()
    {
        var none = FinanceRules.Count("X", new("X", "INR", [], [], [], []), Week, Monday);
        Assert.Equal("Nothing was recorded last week. No invoice is overdue.", FinanceRules.Opening(none));
        var one = FinanceRules.Count("X", new("X", "INR", [], [], [new(Week, "Rent", 10m)], [new("1", "A", "B", Week, Monday.AddDays(-1), 5m, 5m)]), Week, Monday);
        Assert.Equal("INR 0.00 came in and INR 10.00 went out last week: INR 10.00 more out than in. 1 invoice is overdue, INR 5.00 in all, by 1 day.", FinanceRules.Opening(one));
        Assert.Equal("28 December 2026 to 3 January 2027", FinanceRules.Range(Monday));
        Assert.Equal("30 November to 6 December 2026", FinanceRules.Range(new(2026, 11, 30)));
    }

    // ---- Zoho Books ----

    [Fact]
    public async Task Zoho_is_read_page_by_page_and_rows_of_other_weeks_drafts_and_repeats_are_left_out()
    {
        var zoho = new FakeZoho();
        var b = await Client(zoho).ReadAsync(new(2026, 12, 14), new(2026, 12, 27), default);
        Assert.Equal(("Harbourline Estates (test)", "GBP"), (b.Company, b.Currency));
        Assert.Equal(["INV-1", "INV-2"], b.Invoices.Select(i => i.Number));   // on two pages; a draft, a void and an old one left out
        Assert.Equal(110m, b.Invoices[1].Total);                              // USD 100 at 1.1
        Assert.Equal([new BooksPayment(new(2026, 12, 22), 88m)], b.Payments);
        Assert.Equal([new BooksExpense(new(2026, 12, 23), "Rent", 600m)], b.Expenses);
        Assert.Equal(["INV-1"], b.Open.Select(i => i.Number));                // in "unpaid" and "overdue", counted once
        Assert.Equal(1, zoho.Tokens);
        Assert.All(zoho.Calls, c => Assert.StartsWith("GET https://www.zohoapis.in/books/v3/", c));
        Assert.All(zoho.Calls, c => Assert.DoesNotContain("secret", c));
    }

    [Fact]
    public async Task A_token_that_ended_early_is_renewed_once_and_a_refused_key_says_what_to_do()
    {
        var zoho = new FakeZoho { RefuseFirst = 1 };
        await Client(zoho).ReadAsync(Week, Monday, default);
        Assert.Equal(2, zoho.Tokens);

        var always = await Assert.ThrowsAsync<BooksException>(() => Client(new FakeZoho { RefuseFirst = 99 }).ReadAsync(Week, Monday, default));
        Assert.Contains("zoho-connect", always.Message);
        var token = await Assert.ThrowsAsync<BooksException>(() => Client(new FakeZoho { TokenAnswer = """{"error":"invalid_client"}""" }).ReadAsync(Week, Monday, default));
        Assert.Contains("ZOHO_DOMAIN", token.Message);
    }

    [Fact]
    public async Task A_page_that_fails_or_a_record_without_its_amount_gives_no_report()
    {
        Assert.Contains("limit", (await Assert.ThrowsAsync<BooksException>(() => Client(new FakeZoho { FailOn = "expenses", FailWith = HttpStatusCode.TooManyRequests }).ReadAsync(Week, Monday, default))).Message);
        Assert.Contains("without total", (await Assert.ThrowsAsync<BooksException>(() => Client(new FakeZoho { NoTotal = true }).ReadAsync(Week, Monday, default))).Message);
        Assert.Contains("can't see the organisation", (await Assert.ThrowsAsync<BooksException>(() => Client(new FakeZoho(), "999").ReadAsync(Week, Monday, default))).Message);
    }

    [Fact]
    public void The_books_belong_to_one_workspace_and_need_all_four_settings()
    {
        var c = Client(new FakeZoho());
        Assert.True(c.Configured("harbourline"));
        Assert.False(c.Configured("northpaw"));
        Assert.False(new ZohoOptions { ClientId = "a", ClientSecret = "b", RefreshToken = "c" }.Complete);
    }

    private static ZohoBooksClient Client(FakeZoho zoho, string org = "60001") => new(zoho, Options.Create(new ZohoOptions
        { ClientId = "id", ClientSecret = "secret", RefreshToken = "refresh-secret", OrganizationId = org }), TimeProvider.System, NullLogger<ZohoBooksClient>.Instance);

    /// Ignores the date filters, as a new Zoho version might.
    private sealed class FakeZoho : HttpMessageHandler, IHttpClientFactory
    {
        public List<string> Calls { get; } = [];
        public int Tokens { get; private set; }
        public int RefuseFirst { get; set; }
        public string? TokenAnswer { get; init; }
        public string? FailOn { get; init; }
        public HttpStatusCode FailWith { get; init; }
        public bool NoTotal { get; init; }

        public HttpClient CreateClient(string name) => new(this, disposeHandler: false);

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage req, CancellationToken ct)
        {
            var url = req.RequestUri!;
            if (url.Host == "accounts.zoho.in")
            {
                Tokens++;
                return Json(TokenAnswer ?? """{"access_token":"t","expires_in":3600,"api_domain":"https://www.zohoapis.in"}""");
            }
            Calls.Add($"{req.Method} {url}");
            Assert.Equal("Zoho-oauthtoken t", req.Headers.Authorization!.ToString());
            if (RefuseFirst-- > 0) return Json("""{"code":57,"message":"You are not authorized to perform this operation"}""", HttpStatusCode.Unauthorized);
            var path = url.AbsolutePath.Split('/')[^1];
            if (path == FailOn) return Json("""{"code":45,"message":"limit"}""", FailWith);
            const string end = "\"page_context\":{\"has_more_page\":false}";
            const string first = """{"invoice_id":1,"invoice_number":"INV-1","customer_name":"Omar","status":"overdue","date":"2026-12-21","due_date":"2026-12-24","total":1200,"balance":200,"exchange_rate":1}""";
            var query = url.Query;
            return Json(path switch
            {
                "organizations" => """{"code":0,"organizations":[{"organization_id":"60001","name":"Harbourline Estates (test)","currency_code":"GBP"}]}""",
                "invoices" when query.Contains("status=unpaid") || query.Contains("status=overdue") => $$"""{"code":0,"invoices":[{{first}}],{{end}}}""",
                "invoices" when query.Contains("status=") => $$"""{"code":0,"invoices":[],{{end}}}""",
                "invoices" when query.Contains("page=1&") => $$"""{"code":0,"invoices":[{{(NoTotal ? first.Replace("\"total\":1200,", "") : first)}},{"invoice_id":7,"status":"draft","date":"2026-12-22"},{"invoice_id":8,"status":"void","date":"2026-12-22"}],"page_context":[{"has_more_page":true}]}""",
                "invoices" => $$"""{"code":0,"invoices":[{"invoice_id":2,"invoice_number":"INV-2","customer_name":"Nina","status":"paid","date":"2026-12-22","due_date":"","total":"100","balance":"0","exchange_rate":1.1},{"invoice_id":3,"invoice_number":"INV-OLD","customer_name":"Old","status":"paid","date":"2025-01-01","total":5,"balance":0}],{{end}}}""",
                "customerpayments" => """{"code":0,"customerpayments":[{"payment_id":"1","date":"2026-12-22","amount":80,"bcy_amount":88},{"payment_id":"2","date":"2026-12-29","amount":5,"bcy_amount":5}],"page_context":null}""",
                "expenses" => $$"""{"code":0,"expenses":[{"date":"2026-12-23","account_name":"Rent","total":600,"bcy_total":600}],{{end}}}""",
                _ => "{}",
            });
        }

        private static Task<HttpResponseMessage> Json(string text, HttpStatusCode status = HttpStatusCode.OK) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(text, Encoding.UTF8, "application/json") });
    }
}
