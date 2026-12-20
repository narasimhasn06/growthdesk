using System.Text;
using GrowthDesk.Crm.Api.Payments;

namespace GrowthDesk.Crm.Tests;

/// Day 22: the payment rules on their own: Razorpay's signature, reading its webhook bodies, money, offers, grant states.
public sealed class PaymentRulesTests
{
    [Fact]
    public void A_signature_is_HMAC_SHA256_hex_of_the_raw_body_and_anything_else_is_refused()
    {
        var body = Encoding.UTF8.GetBytes("""{"a":1,"b":2,"c":{"d":3}}""");
        // Razorpay's own example: this body, secret 123456
        Assert.True(PaymentRules.SignatureValid("2fe04e22977002e6c7cb553adab8b460cb9e2a4970d5953cb27a8472752e3bbc", body, "123456"));
        Assert.True(PaymentRules.SignatureValid(PaymentRules.Sign(body, "123456").ToUpperInvariant(), body, "123456"));
        Assert.False(PaymentRules.SignatureValid(PaymentRules.Sign(body, "other"), body, "123456"));
        Assert.False(PaymentRules.SignatureValid("not hex", body, "123456"));
        Assert.False(PaymentRules.SignatureValid(null, body, "123456"));
        Assert.False(PaymentRules.SignatureValid(PaymentRules.Sign(body, "123456"), body, ""));
        Assert.False(PaymentRules.SignatureValid(PaymentRules.Sign(body, "123456"), Encoding.UTF8.GetBytes("""{"a":1}"""), "123456"));
    }

    [Fact]
    public void A_paid_link_event_is_read_with_its_payment_link_and_notes()
    {
        var e = PaymentRules.Parse("""
            {"entity":"event","account_id":"acc_1","event":"payment_link.paid","contains":["payment_link","order","payment"],"created_at":1749618372,
             "payload":{
               "payment_link":{"entity":{"id":"plink_A1","reference_id":"0193f2a1b2c34d5e8f90a1b2c3d4e5f6","status":"paid","amount":149900,"amount_paid":149900,
                 "short_url":"https://rzp.io/rzp/abc","notes":{"growthdesk_payment":"0193f2a1b2c34d5e8f90a1b2c3d4e5f6"}}},
               "order":{"entity":{"id":"order_1"}},
               "payment":{"entity":{"id":"pay_X9","amount":149900,"currency":"INR","status":"captured","order_id":"order_1","method":"upi",
                 "email":"asha@example.com","contact":"+919876543210","notes":{"growthdesk_payment":"0193f2a1b2c34d5e8f90a1b2c3d4e5f6","n":7},
                 "error_description":null,"amount_refunded":0,"created_at":1749618370}}}}
            """);
        Assert.Equal("payment_link.paid", e.Event);
        Assert.Equal(new DateTime(2025, 6, 11, 5, 6, 12, DateTimeKind.Utc), e.CreatedAt);
        Assert.Equal(("pay_X9", 149900L, "upi", "asha@example.com"), (e.Payment!.Id, e.Payment.Amount, e.Payment.Method, e.Payment.Email));
        Assert.Equal("7", e.Payment.Notes["n"]);   // a number in the notes is read as text
        Assert.Equal(("plink_A1", 149900L), (e.Link!.Id, e.Link.AmountPaid));
        Assert.Null(e.Refund);
        Assert.Equal(Guid.Parse("0193f2a1-b2c3-4d5e-8f90-a1b2c3d4e5f6"), PaymentRules.OurPaymentId(e));
    }

    [Fact]
    public void Notes_sent_as_an_empty_array_are_no_notes_and_the_link_reference_finds_the_payment()
    {
        var id = Guid.CreateVersion7();
        var json = """
            {"event":"payment_link.paid","payload":{"payment_link":{"entity":{"id":"plink_B","reference_id":"REF","notes":[]}},
             "payment":{"entity":{"id":"pay_B","amount":100,"notes":[]}}}}
            """.Replace("REF", PaymentRules.Reference(id));
        var e = PaymentRules.Parse(json);
        Assert.Empty(e.Payment!.Notes);
        Assert.Equal(id, PaymentRules.OurPaymentId(e));
        Assert.Null(PaymentRules.OurPaymentId(PaymentRules.Parse("""{"event":"payment.failed","payload":{"payment":{"entity":{"id":"pay_C","notes":[]}}}}""")));
    }

    [Fact]
    public void A_refund_is_read_with_the_payment_it_belongs_to()
    {
        var e = PaymentRules.Parse("""
            {"event":"refund.processed","created_at":1700000100,"payload":{"refund":{"entity":{"id":"rfnd_1","payment_id":"pay_X9","amount":50000,
              "currency":"INR","status":"processed","created_at":1700000100}},"payment":{"entity":{"id":"pay_X9","amount":149900}}}}
            """);
        Assert.Equal(("rfnd_1", "pay_X9", 50000L), (e.Refund!.Id, e.Refund.PaymentId, e.Refund.Amount));
        Assert.Throws<System.Text.Json.JsonException>(() => PaymentRules.Parse("""{"payload":{}}"""));
    }

    [Fact]
    public void Money_offers_grants_and_refunds_follow_the_rules()
    {
        Assert.Equal("₹1,499.00", PaymentRules.Money(149_900, "INR"));
        Assert.Equal("AED 49.50", PaymentRules.Money(4_950, "AED"));

        Assert.Null(PaymentRules.CheckOffer("Puppy Training Club", 1499m, 56));
        Assert.Null(PaymentRules.CheckOffer("Members", 1m, null));
        Assert.Equal("name", PaymentRules.CheckOffer(" x ", 1499m, null)?.Field);
        Assert.Equal("amount", PaymentRules.CheckOffer("Club", 0.5m, null)?.Field);
        Assert.Equal("amount", PaymentRules.CheckOffer("Club", 50_001m, null)?.Field);
        Assert.Equal("amount", PaymentRules.CheckOffer("Club", 10.555m, null)?.Field);
        Assert.Equal("amount", PaymentRules.CheckOffer("Club", null, null)?.Field);
        Assert.Equal("accessDays", PaymentRules.CheckOffer("Club", 10m, 0)?.Field);

        var t = new DateTime(2026, 12, 20, 10, 0, 0, DateTimeKind.Utc);
        Assert.Equal(t.AddDays(56), PaymentRules.EndsAt(t, 56));
        Assert.Null(PaymentRules.EndsAt(t, null));
        Assert.Equal("Active", PaymentRules.GrantState(GrantStatus.Active, null, t));
        Assert.Equal("Active", PaymentRules.GrantState(GrantStatus.Active, t.AddDays(1), t));
        Assert.Equal("Ended", PaymentRules.GrantState(GrantStatus.Active, t, t));
        Assert.Equal("Revoked", PaymentRules.GrantState(GrantStatus.Revoked, t.AddDays(1), t));

        Assert.Equal(PaymentStatus.PartlyRefunded, PaymentRules.AfterRefund(149_900, 50_000));
        Assert.Equal(PaymentStatus.Refunded, PaymentRules.AfterRefund(149_900, 149_900));

        Assert.True(PaymentRules.Handles("payment_link.paid"));
        Assert.True(PaymentRules.Handles("refund.processed"));
        Assert.False(PaymentRules.Handles("order.paid"));
        var id = Guid.CreateVersion7();
        Assert.Equal(32, PaymentRules.Reference(id).Length);
        Assert.Equal(id, PaymentRules.FromReference(PaymentRules.Reference(id)));
        Assert.Null(PaymentRules.FromReference("#425"));
    }

    [Fact]
    public void Razorpay_errors_become_a_sentence()
    {
        Assert.Equal("Razorpay: The amount must be at least INR 1.00",
            RazorpayClient.ErrorOf("""{"error":{"code":"BAD_REQUEST_ERROR","description":"The amount must be at least INR 1.00"}}""", 400));
        Assert.StartsWith("Razorpay refused the keys", RazorpayClient.ErrorOf("""{"error":{"description":"Authentication failed"}}""", 401));
        Assert.Equal("Razorpay answered 502.", RazorpayClient.ErrorOf("<html>", 502));
    }
}
