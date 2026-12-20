using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using GrowthDesk.Crm.Api.Commerce;
using GrowthDesk.Crm.Api.Data;
using GrowthDesk.Crm.Api.Payments;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace GrowthDesk.Crm.Tests;

/// Day 22 against the real database, with Razorpay and the access provider faked: a payment link paid through a signed
/// webhook grants access once (duplicates and a second event for the same payment change nothing), a full refund revokes
/// it, a failed attempt grants nothing, a refund that overtakes its payment waits in the queue, the samples, and who may
/// do what.
[Collection(CrmCollection.Name)]
public sealed class PaymentTests(CrmFactory factory)
{
    private const string Admin = "admin@growthdesk.test", Vera = "viewer@growthdesk.test";
    private const string Ws = "/api/crm/w/northpaw";
    private const string Hook = "/api/hooks/razorpay/northpaw";

    private HttpClient AsAdmin => factory.As(Admin, "Admin");
    private HttpClient AsVera => factory.As(Vera, "Viewer");

    [Fact]
    public async Task A_paid_link_grants_access_once_and_a_full_refund_revokes_it()
    {
        Reset();
        var offer = await NewOffer(56);
        var link = await NewLink(offer);
        var id = Guid.Parse(link.GetProperty("id").GetString()!);
        Assert.Equal(("LinkSent", 149_900L), (link.GetProperty("status").GetString(), link.GetProperty("amountMinor").GetInt64()));
        var sent = factory.Razorpay.Links.Last();
        Assert.Equal((149_900L, "INR", PaymentRules.Reference(id)), (sent.Amount, sent.Currency, sent.ReferenceId));
        Assert.Equal(PaymentRules.Reference(id), sent.Notes[PaymentRules.NoteKey]);
        var p = Record(id, link);

        // the door: a wrong signature and a missing event id are refused, nothing is stored
        var paid = PaymentService.Paid(p, $"pay_{Short()}", Unix(DateTime.UtcNow));
        Assert.Equal(HttpStatusCode.Unauthorized, (await Send(paid, Evt(), secret: "wrong")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Send(paid, null)).StatusCode);

        // paid, then the same delivery again: stored once
        var evt = Evt();
        Assert.Equal("Queued", (await Json(await Send(paid, evt))).GetProperty("outcome").GetString());
        Assert.Equal("Duplicate", (await Json(await Send(paid, evt))).GetProperty("outcome").GetString());
        await Run();
        var (row, grant) = await Find(id);
        Assert.Equal(("Paid", "card"), (row.GetProperty("status").GetString(), row.GetProperty("method").GetString()));
        Assert.Equal("Active", grant!.Value.GetProperty("state").GetString());
        Assert.Equal("Synced", grant.Value.GetProperty("providerState").GetString());
        var ends = grant.Value.GetProperty("endsAt").GetDateTime();
        Assert.InRange(ends, DateTime.UtcNow.AddDays(56).AddMinutes(-5), DateTime.UtcNow.AddDays(56).AddMinutes(5));
        var grantId = Guid.Parse(grant.Value.GetProperty("id").GetString()!);
        Assert.Equal(new[] {"access.granted"}, factory.Access.For(grantId).Select(c => c.Event));

        // payment.captured for the same payment: a new event, stored, but it changes nothing
        await Json(await Send(PaymentService.Captured(p, row.GetProperty("paymentId").GetString()!, Unix(DateTime.UtcNow)), Evt()));
        await Run();
        Assert.Single(factory.Access.For(grantId));
        Assert.Equal(1, await Count<AccessGrant>(g => g.PaymentId == id));
        var captured = (await Deliveries()).First(d => d.GetProperty("topic").GetString() == "payment.captured");
        Assert.Equal("Skipped", captured.GetProperty("status").GetString());
        Assert.StartsWith("Already applied", captured.GetProperty("note").GetString());

        // the payer is a contact tagged member
        using (var scope = Scope())
        {
            var contact = await scope.ServiceProvider.GetRequiredService<CrmDb>().Contacts.IgnoreQueryFilters().SingleAsync(c => c.Email == p.Email);
            Assert.Contains("member", contact.Tags);
        }

        // part refunded: access stays; the same refund again (a new event id) is counted once; the rest refunded: revoked
        var payId = row.GetProperty("paymentId").GetString()!;
        var refund = $"rfnd_{Short()}";
        await Json(await Send(PaymentService.Refund(p, payId, refund, 50_000, Unix(DateTime.UtcNow)), Evt()));
        await Json(await Send(PaymentService.Refund(p, payId, refund, 50_000, Unix(DateTime.UtcNow)), Evt()));
        await Run();
        (row, grant) = await Find(id);
        Assert.Equal(("PartlyRefunded", 50_000L), (row.GetProperty("status").GetString(), row.GetProperty("refundedMinor").GetInt64()));
        Assert.Equal("Active", grant!.Value.GetProperty("state").GetString());

        await Json(await Send(PaymentService.Refund(p, payId, $"rfnd_{Short()}", 99_900, Unix(DateTime.UtcNow)), Evt()));
        await Run();
        (row, grant) = await Find(id);
        Assert.Equal(("Refunded", 149_900L), (row.GetProperty("status").GetString(), row.GetProperty("refundedMinor").GetInt64()));
        Assert.Equal(("Revoked", "Refunded in full"), (grant!.Value.GetProperty("state").GetString(), grant.Value.GetProperty("revokedReason").GetString()));
        Assert.Equal(new[] {"access.granted", "access.revoked"}, factory.Access.For(grantId).Select(c => c.Event));
    }

    [Fact]
    public async Task A_failed_attempt_grants_nothing_and_a_refund_that_overtakes_its_payment_waits()
    {
        Reset();
        var offer = await NewOffer(null);
        var link = await NewLink(offer);
        var id = Guid.Parse(link.GetProperty("id").GetString()!);
        var p = Record(id, link);
        var now = DateTime.UtcNow;

        await Json(await Send(PaymentService.Failed(p, $"pay_{Short()}", Unix(now)), Evt()));
        await Run();
        var (row, grant) = await Find(id);
        Assert.Equal(("Failed", 1), (row.GetProperty("status").GetString(), row.GetProperty("failedAttempts").GetInt32()));
        Assert.Contains("declined", row.GetProperty("lastError").GetString());
        Assert.Null(grant);

        // the refund arrives first: it waits for its payment
        var payId = $"pay_{Short()}";
        await Json(await Send(PaymentService.Refund(p, payId, $"rfnd_{Short()}", 149_900, Unix(now.AddSeconds(30))), Evt()));
        await Run();
        var waiting = (await Deliveries()).First(d => d.GetProperty("topic").GetString() == "refund.processed");
        Assert.Equal("Failed", waiting.GetProperty("status").GetString());
        Assert.Contains("arrived before its payment", waiting.GetProperty("note").GetString());

        await Json(await Send(PaymentService.Paid(p, payId, Unix(now.AddSeconds(10))), Evt()));
        await Run();
        (row, grant) = await Find(id);
        Assert.Equal("Paid", row.GetProperty("status").GetString());
        Assert.Null(grant!.Value.GetProperty("endsAt").GetString());   // an offer with no end

        await Run(DateTime.UtcNow.AddMinutes(2));   // the retry is due a minute later
        (row, grant) = await Find(id);
        Assert.Equal(("Refunded", "Revoked"), (row.GetProperty("status").GetString(), grant!.Value.GetProperty("state").GetString()));
    }

    [Fact]
    public async Task Samples_go_through_the_queue_and_only_a_manager_changes_anything()
    {
        Reset();
        var overview = await Json(await AsVera.GetAsync($"{Ws}/payments"));   // a viewer reads
        Assert.Equal($"/api/hooks/razorpay/northpaw", overview.GetProperty("hookPath").GetString());
        Assert.Equal(HttpStatusCode.Forbidden, (await AsVera.PostAsJsonAsync($"{Ws}/payments/samples", new { kind = "paid" })).StatusCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await AsVera.PostAsJsonAsync($"{Ws}/payments/offers", new { name = "Nope", amount = 10 })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync($"{Ws}/payments/samples", new { kind = "chargeback" })).StatusCode);

        var paid = await Sample("paid");
        Assert.Equal("Paid", paid.GetProperty("payment").GetProperty("status").GetString());
        Assert.True(paid.GetProperty("payment").GetProperty("sample").GetBoolean());

        var failed = await Sample("failed");
        Assert.Equal(new[] {"payment.failed (card declined): Queued", "payment_link.paid (second try): Queued"}, Steps(failed));
        Assert.Equal(("Paid", 1), (failed.GetProperty("payment").GetProperty("status").GetString(),
            failed.GetProperty("payment").GetProperty("failedAttempts").GetInt32()));

        var refunded = await Sample("refund");
        Assert.Equal("Refunded", refunded.GetProperty("payment").GetProperty("status").GetString());
        var (_, refundGrant) = await Find(Guid.Parse(refunded.GetProperty("payment").GetProperty("id").GetString()!));
        Assert.Equal("Revoked", refundGrant!.Value.GetProperty("state").GetString());

        var dup = await Sample("duplicate");
        Assert.Equal(new[] {"payment_link.paid: Queued", "payment_link.paid again, same event id: Duplicate (not stored again)",
            "payment.captured for the same payment: Queued"}, Steps(dup));
        var dupId = Guid.Parse(dup.GetProperty("payment").GetProperty("id").GetString()!);
        Assert.Equal(1, await Count<AccessGrant>(g => g.PaymentId == dupId));
        var grantId = Guid.Parse(dup.GetProperty("payment").GetProperty("grantId").GetString()!);
        Assert.Single(factory.Access.For(grantId));
    }

    [Fact]
    public async Task Offers_and_links_are_checked_and_a_provider_that_is_down_can_be_synced_later()
    {
        Reset();
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync($"{Ws}/payments/offers", new { name = "Cheap", amount = 0.5 })).StatusCode);
        var offer = await NewOffer(30);
        var name = offer.GetProperty("name").GetString();
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsJsonAsync($"{Ws}/payments/offers", new { name, amount = 10 })).StatusCode);
        var offerId = offer.GetProperty("id").GetString();

        // links: who pays, keys set, Razorpay answering, the offer switched on
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync($"{Ws}/payments/links", new { offerId, name = "No Way" })).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await AsAdmin.PostAsJsonAsync($"{Ws}/payments/links", new { name = "No Offer", email = "a@example.com" })).StatusCode);
        factory.Razorpay.IsConfigured = false;
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsJsonAsync($"{Ws}/payments/links", new { offerId, name = "Asha", email = "a@example.com" })).StatusCode);
        factory.Razorpay.IsConfigured = true;
        factory.Razorpay.FailWith = "Razorpay refused the keys: Authentication failed";
        var refused = await AsAdmin.PostAsJsonAsync($"{Ws}/payments/links", new { offerId, name = "Asha", email = "a@example.com" });
        Assert.Equal(HttpStatusCode.BadGateway, refused.StatusCode);
        Assert.Contains("Authentication failed", await refused.Content.ReadAsStringAsync());
        factory.Razorpay.FailWith = null;
        await Json(await AsAdmin.PutAsJsonAsync($"{Ws}/payments/offers/{offerId}", new { active = false }));
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsJsonAsync($"{Ws}/payments/links", new { offerId, name = "Asha", email = "a@example.com" })).StatusCode);
        var resumed = await Json(await AsAdmin.PutAsJsonAsync($"{Ws}/payments/offers/{offerId}", new { active = true }));
        Assert.Equal((30, 149_900L), (resumed.GetProperty("accessDays").GetInt32(), resumed.GetProperty("amountMinor").GetInt64()));   // the rest kept

        // the provider is down: access is granted anyway and marked Failed; Retry sync tells it later
        factory.Access.Fail = true;
        var link = await NewLink(offer);
        var id = Guid.Parse(link.GetProperty("id").GetString()!);
        await Json(await Send(PaymentService.Paid(Record(id, link), $"pay_{Short()}", Unix(DateTime.UtcNow)), Evt()));
        await Run();
        var (_, grant) = await Find(id);
        Assert.Equal(("Active", "Failed"), (grant!.Value.GetProperty("state").GetString(), grant.Value.GetProperty("providerState").GetString()));
        var grantId = grant.Value.GetProperty("id").GetString();
        factory.Access.Fail = false;
        Assert.Equal(HttpStatusCode.Forbidden, (await AsVera.PostAsync($"{Ws}/payments/grants/{grantId}/sync", null)).StatusCode);
        var synced = await Json(await AsAdmin.PostAsync($"{Ws}/payments/grants/{grantId}/sync", null));
        Assert.Equal("Synced", synced.GetProperty("providerState").GetString());

        // revoked by hand, once
        var revoked = await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/payments/grants/{grantId}/revoke", new { reason = "Asked to leave" }));
        Assert.Equal(("Revoked", "Asked to leave"), (revoked.GetProperty("state").GetString(), revoked.GetProperty("revokedReason").GetString()));
        Assert.Equal(new[] {"access.granted", "access.revoked"}, factory.Access.For(Guid.Parse(grantId!)).Select(c => c.Event));
        Assert.Equal(HttpStatusCode.Conflict, (await AsAdmin.PostAsJsonAsync($"{Ws}/payments/grants/{grantId}/revoke", new { })).StatusCode);
    }

    // ---- helpers ----

    private void Reset()
    {
        factory.Razorpay.IsConfigured = true;
        factory.Razorpay.FailWith = null;
        factory.Access.Fail = false;
    }

    private static string Short() => Guid.NewGuid().ToString("N")[..14];
    private static string Evt() => $"evt_{Short()}";
    private static long Unix(DateTime t) => new DateTimeOffset(t, TimeSpan.Zero).ToUnixTimeSeconds();
    private IServiceScope Scope() => factory.Services.CreateScope();

    private async Task<JsonElement> NewOffer(int? days) =>
        await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/payments/offers", new { name = $"Test Club {Short()}", amount = 1499, accessDays = days }));

    private async Task<JsonElement> NewLink(JsonElement offer) =>
        await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/payments/links",
            new { offerId = offer.GetProperty("id").GetString(), name = "Asha Test", email = $"asha.{Short()}@example.com" }));

    /// The record as the webhook bodies need it.
    private static PaymentRecord Record(Guid id, JsonElement link) => new()
    {
        Id = id, LinkId = link.GetProperty("linkId").GetString(), AmountMinor = link.GetProperty("amountMinor").GetInt64(),
        Currency = "INR", Email = link.GetProperty("email").GetString(),
    };

    private Task<HttpResponseMessage> Send(string body, string? eventId, string secret = CrmFactory.RazorpaySecret)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, Hook) { Content = new StringContent(body, Encoding.UTF8, "application/json") };
        req.Headers.Add(PaymentRules.SignatureHeader, PaymentRules.Sign(Encoding.UTF8.GetBytes(body), secret));
        if (eventId is not null) req.Headers.Add(PaymentRules.EventIdHeader, eventId);
        return factory.CreateClient().SendAsync(req);
    }

    private async Task Run(DateTime? at = null)
    {
        Guid northpaw;
        using (var scope = Scope())
            northpaw = await scope.ServiceProvider.GetRequiredService<CrmDb>().Workspaces.Where(w => w.Slug == "northpaw").Select(w => w.Id).SingleAsync();
        await factory.Services.GetRequiredService<CommerceProcessor>().RunOnceAsync(at ?? DateTime.UtcNow, CancellationToken.None, northpaw);
    }

    private async Task<(JsonElement Payment, JsonElement? Grant)> Find(Guid id)
    {
        var o = await Json(await AsAdmin.GetAsync($"{Ws}/payments"));
        var payment = o.GetProperty("payments").EnumerateArray().Single(p => p.GetProperty("id").GetString() == id.ToString());
        var grant = o.GetProperty("grants").EnumerateArray().Where(g => g.GetProperty("paymentId").GetString() == id.ToString())
            .Select(g => (JsonElement?)g).FirstOrDefault();
        return (payment, grant);
    }

    private async Task<List<JsonElement>> Deliveries() =>
        (await Json(await AsAdmin.GetAsync($"{Ws}/payments"))).GetProperty("deliveries").EnumerateArray().ToList();

    private async Task<int> Count<T>(System.Linq.Expressions.Expression<Func<T, bool>> where) where T : class
    {
        using var scope = Scope();
        return await scope.ServiceProvider.GetRequiredService<CrmDb>().Set<T>().IgnoreQueryFilters().CountAsync(where);
    }

    private async Task<JsonElement> Sample(string kind) => await Json(await AsAdmin.PostAsJsonAsync($"{Ws}/payments/samples", new { kind }));

    private static List<string> Steps(JsonElement r) => r.GetProperty("steps").EnumerateArray().Select(s => s.GetString()!).ToList();

    private static async Task<JsonElement> Json(HttpResponseMessage res)
    {
        var text = await res.Content.ReadAsStringAsync();
        Assert.True(res.IsSuccessStatusCode, $"{(int)res.StatusCode}: {text}");
        return JsonDocument.Parse(text).RootElement.Clone();
    }
}
