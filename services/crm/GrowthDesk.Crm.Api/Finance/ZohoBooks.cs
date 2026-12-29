using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Microsoft.Extensions.Options;

namespace GrowthDesk.Crm.Api.Finance;

/// ZOHO_* in .env, Zoho__* on Render. The refresh token comes from scripts/zoho-connect.mjs and may only read.
public sealed class ZohoOptions
{
    public string ClientId { get; set; } = "";
    public string ClientSecret { get; set; } = "";
    public string RefreshToken { get; set; } = "";
    public string OrganizationId { get; set; } = "";
    public string Domain { get; set; } = "in";               // the data centre the account is in
    public string Workspace { get; set; } = "harbourline";   // whose books these are

    public bool Complete => new[] { ClientId, ClientSecret, RefreshToken, OrganizationId }.All(v => !string.IsNullOrWhiteSpace(v));
}

/// Day 32: reading Zoho's answers, apart from HTTP.
public static class ZohoAnswers
{
    /// Zoho's data centres with the plain address pattern.
    public static readonly string[] Domains = ["com", "eu", "in", "com.au", "jp", "sa", "uk"];

    /// An invoice in the list has no base-currency amount, only the rate.
    public static BooksInvoice Invoice(JsonElement e)
    {
        var rate = Amount(e, "exchange_rate", 1m);
        if (rate <= 0) rate = 1m;
        return new(Str(e, "invoice_id") ?? "", Str(e, "invoice_number") ?? "", Str(e, "customer_name") ?? "", Day(e, "date") ?? throw Unreadable("an invoice without a date"),
            Day(e, "due_date"), Money(Amount(e, "total") * rate), Money(Amount(e, "balance") * rate));
    }

    /// bcy = base currency.
    public static BooksPayment Payment(JsonElement e) => new(Day(e, "date") ?? throw Unreadable("a payment without a date"), Money(Base(e, "bcy_amount", "amount")));

    public static BooksExpense Expense(JsonElement e) => new(Day(e, "date") ?? throw Unreadable("an expense without a date"),
        Str(e, "account_name") is { Length: > 0 } a ? a : "Other", Money(Base(e, "bcy_total", "total")));

    public static bool Counts(JsonElement invoice) => Str(invoice, "status")?.ToLowerInvariant() is not ("draft" or "void");

    /// page_context is an object, in some of Zoho's examples an array with one.
    public static bool HasMore(JsonElement root)
    {
        if (!root.TryGetProperty("page_context", out var p)) return false;
        if (p.ValueKind == JsonValueKind.Array) p = p.EnumerateArray().FirstOrDefault();
        return p.ValueKind == JsonValueKind.Object && p.TryGetProperty("has_more_page", out var m) && m.ValueKind == JsonValueKind.True;
    }

    /// The token endpoint says no with 200 and {"error":"..."}.
    public static string TokenError(string? code) => code switch
    {
        "invalid_client" or "invalid_client_secret" => "Zoho didn't accept the client id and secret, or ZOHO_DOMAIN names another data centre.",
        "invalid_code" or "invalid_token" => "Zoho no longer accepts the saved key: run scripts/zoho-connect.mjs again.",
        null or "" => "Zoho's token answer had no access token.",
        _ => $"Zoho refused the token request ({code}).",
    };

    public static BooksException Unreadable(string what) => new($"Zoho Books sent {what}, so no report was made.");

    private static decimal Base(JsonElement e, string baseName, string name) =>
        e.TryGetProperty(baseName, out _) ? Amount(e, baseName) : Amount(e, name) * Amount(e, "exchange_rate", 1m);

    private static decimal Money(decimal v) => Math.Round(v, 2, MidpointRounding.AwayFromZero);

    /// A number, or a number in a string. A missing amount is an error, not a zero.
    private static decimal Amount(JsonElement e, string name, decimal? missing = null)
    {
        if (Str(e, name) is { Length: > 0 } s)
            return decimal.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var v) ? v : throw Unreadable($"an amount that isn't a number ({name})");
        return missing ?? throw Unreadable($"a record without {name}");
    }

    private static DateOnly? Day(JsonElement e, string name) =>
        DateOnly.TryParseExact(Str(e, name), "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : null;

    internal static string? Str(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v)
        ? v.ValueKind switch { JsonValueKind.String => v.GetString()?.Trim(), JsonValueKind.Number => v.GetRawText(), _ => null } : null;
}

/// Day 32: the Zoho Books API v3 over HTTP, reading only. An access token lives an hour; it is kept in memory and renewed five
/// minutes before that, or when Zoho refuses it. Rows are filtered here again by date, so a filter Zoho ignores can't
/// put another week's money into the report.
public sealed class ZohoBooksClient(IHttpClientFactory http, IOptions<ZohoOptions> options, TimeProvider clock, ILogger<ZohoBooksClient> log) : IBooks
{
    public const string HttpClientName = "zoho";
    public const int PerPage = 200, MaxPages = 25;

    /// "overdue" and "partially_paid" may or may not be part of "unpaid" and "sent": asked one by one, counted once.
    private static readonly string[] OpenStatuses = ["unpaid", "sent", "viewed", "overdue", "partially_paid"];

    private readonly SemaphoreSlim _gate = new(1, 1);
    private string _token = "";
    private DateTime _expires;

    private ZohoOptions O => options.Value;
    private string Domain => ZohoAnswers.Domains.Contains(O.Domain.Trim()) ? O.Domain.Trim()
        : throw new BooksException($"ZOHO_DOMAIN must be one of {string.Join(", ", ZohoAnswers.Domains)}.");

    public bool Configured(string slug) => O.Complete && string.Equals(slug, O.Workspace.Trim(), StringComparison.OrdinalIgnoreCase);

    public async Task<BooksData> ReadAsync(DateOnly from, DateOnly to, CancellationToken ct)
    {
        try
        {
            var orgs = await GetAsync("organizations", [], ct);
            var org = Rows(orgs, "organizations").FirstOrDefault(o => ZohoAnswers.Str(o, "organization_id") == O.OrganizationId.Trim());
            if (org.ValueKind != JsonValueKind.Object) throw new BooksException("This Zoho key can't see the organisation in ZOHO_ORGANIZATION_ID.");

            string[] dates = [$"date_start={from:yyyy-MM-dd}", $"date_end={to:yyyy-MM-dd}"];
            var invoices = (await AllAsync("invoices", dates, ct)).Where(ZohoAnswers.Counts).Select(ZohoAnswers.Invoice)
                .Where(i => i.Date >= from && i.Date <= to).DistinctBy(i => i.Id).ToList();
            var payments = (await AllAsync("customerpayments", dates, ct, "customer_payments", "customerpayments")).Select(ZohoAnswers.Payment)
                .Where(p => p.Date >= from && p.Date <= to).ToList();
            var expenses = (await AllAsync("expenses", dates, ct)).Select(ZohoAnswers.Expense).Where(x => x.Date >= from && x.Date <= to).ToList();
            var open = new List<BooksInvoice>();
            foreach (var status in OpenStatuses)
                open.AddRange((await AllAsync("invoices", [$"status={status}"], ct)).Where(ZohoAnswers.Counts).Select(ZohoAnswers.Invoice));
            return new(ZohoAnswers.Str(org, "name") ?? "", (ZohoAnswers.Str(org, "currency_code") ?? "").ToUpperInvariant(), invoices, payments, expenses,
                open.Where(i => i.Balance > 0).DistinctBy(i => i.Id).ToList());
        }
        catch (Exception ex) when (ex is HttpRequestException or JsonException || (ex is TaskCanceledException && !ct.IsCancellationRequested))
        {
            log.LogWarning("Zoho Books could not be read: {Reason}", ex.Message);
            throw new BooksException(ex switch
            {
                TaskCanceledException => "Zoho Books didn't answer in time.",
                JsonException => "Zoho Books sent an answer that can't be read.",
                _ => "Zoho Books could not be reached.",
            });
        }
    }

    private async Task<List<JsonElement>> AllAsync(string path, string[] query, CancellationToken ct, params string[] names)
    {
        var rows = new List<JsonElement>();
        for (var page = 1; page <= MaxPages; page++)
        {
            var root = await GetAsync(path, [.. query, $"page={page}", $"per_page={PerPage}"], ct);
            rows.AddRange(Rows(root, names.Length > 0 ? names : [path]));
            if (!ZohoAnswers.HasMore(root)) return rows;
        }
        throw new BooksException($"Zoho Books has more than {PerPage * MaxPages:N0} rows in {path}, too many for this report.");
    }

    private static List<JsonElement> Rows(JsonElement root, params string[] names)
    {
        foreach (var name in names)
            if (root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array) return a.EnumerateArray().ToList();
        throw ZohoAnswers.Unreadable($"an answer without {names[0]}");
    }

    private async Task<JsonElement> GetAsync(string path, string[] query, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            var token = await TokenAsync(ct);
            var url = $"https://www.zohoapis.{Domain}/books/v3/{path}?" + string.Join("&", [$"organization_id={Uri.EscapeDataString(O.OrganizationId.Trim())}", .. query]);
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.Authorization = new AuthenticationHeaderValue("Zoho-oauthtoken", token);
            using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            if (res.StatusCode == HttpStatusCode.Unauthorized && attempt == 1) { _token = ""; continue; }   // ended early: once
            if (!res.IsSuccessStatusCode) throw new BooksException(Refused(res.StatusCode, text));
            using var doc = JsonDocument.Parse(text);
            return ZohoAnswers.Str(doc.RootElement, "code") is null or "0" ? doc.RootElement.Clone() : throw new BooksException(Refused(res.StatusCode, text));
        }
    }

    private static string Refused(HttpStatusCode status, string body)
    {
        string? message = null;
        try { using var doc = JsonDocument.Parse(body); message = ZohoAnswers.Str(doc.RootElement, "message"); }
        catch (JsonException) { /* not JSON: the status says enough */ }
        return status switch
        {
            HttpStatusCode.TooManyRequests => "Zoho Books' limit on calls is used up for now.",
            HttpStatusCode.Unauthorized => "Zoho Books refused the key, or it may not read this: run scripts/zoho-connect.mjs again.",
            _ => $"Zoho Books answered {(int)status}{(string.IsNullOrEmpty(message) ? "" : $": {(message.Length <= 160 ? message : message[..160])}")}.",
        };
    }

    private async Task<string> TokenAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var now = clock.GetUtcNow().UtcDateTime;
            if (_token.Length > 0 && _expires > now.AddMinutes(5)) return _token;
            using var req = new HttpRequestMessage(HttpMethod.Post, $"https://accounts.zoho.{Domain}/oauth/v2/token")
            {
                Content = new FormUrlEncodedContent(new Dictionary<string, string>
                {
                    ["grant_type"] = "refresh_token", ["refresh_token"] = O.RefreshToken.Trim(), ["client_id"] = O.ClientId.Trim(), ["client_secret"] = O.ClientSecret.Trim(),
                }),
            };
            using var res = await http.CreateClient(HttpClientName).SendAsync(req, ct);
            var text = await res.Content.ReadAsStringAsync(ct);
            using var doc = JsonDocument.Parse(text);
            var token = ZohoAnswers.Str(doc.RootElement, "access_token");
            if (string.IsNullOrEmpty(token)) throw new BooksException(ZohoAnswers.TokenError(ZohoAnswers.Str(doc.RootElement, "error")));
            var seconds = int.TryParse(ZohoAnswers.Str(doc.RootElement, "expires_in"), out var s) && s is > 0 and <= 86_400 ? s : 3600;
            (_token, _expires) = (token, now.AddSeconds(seconds));
            return token;
        }
        finally { _gate.Release(); }
    }
}
