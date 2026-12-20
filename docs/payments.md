# Payments and access (Day 22)

Northpaw sells access: an online **Puppy Training Club** (8 weeks) and a members' **Treat Tasters' Circle**. A manager
sends a Razorpay payment link; when it is paid, the payer gets access; a full refund takes it away; a failed attempt
gives nothing. Access lives with an **access provider**, which stands in for Kajabi, Skool or Whop: GrowthDesk keeps
its own list either way, and with a webhook URL set it tells the provider each change.

Razorpay runs in **test mode** (Stripe doesn't take accounts from India): test keys, test cards and test UPI, no money moves.

## How a payment flows

```
Manager ─ POST /payments/links ─▶ GrowthDesk ─ POST /v1/payment_links ─▶ Razorpay ─▶ short_url (rzp.io/…)
                                     (reference_id + notes.growthdesk_payment = our payment id)
Customer pays on Razorpay's page
Razorpay ─ POST /api/hooks/razorpay/northpaw ─▶ gateway ─▶ CRM: signature checked, stored once by
           (X-Razorpay-Signature, x-razorpay-event-id)        x-razorpay-event-id, answered 200 at once
Commerce worker ─▶ PaymentHandler: Paid ─▶ access granted ─▶ access provider told (access.granted)
                                   Refunded in full ─▶ access revoked ─▶ provider told (access.revoked)
```

Razorpay's webhooks share the Shopify queue (`commerce_events`, `Source = Razorpay`): the same store-once check, retries
after 1, 5 and 15 minutes, 1 and 4 hours, then Dead with a Retry button. They show on the Payments page's webhook log,
not the Commerce one.

## Never applied twice

Three layers, each enough on its own for its case:

1. **The delivery**: `commerce_events` has a unique (workspace, source, delivery id); the delivery id is
   `x-razorpay-event-id`, unique per event, so a redelivered event is answered "Duplicate" and not stored.
2. **The business step**: `payment_link.paid` and `payment.captured` are two events for one payment. The handler checks the
   payment's state first ("Already applied"); a refund id already counted is skipped (`RefundIds`).
3. **The database**: one grant per payment (unique index on `access_grants.PaymentId`), one record per link and per
   Razorpay payment id.

A refund that overtakes its payment throws "not ready", so the queue tries it again a minute later, after the payment.

## Events

| Event | What GrowthDesk does |
| --- | --- |
| `payment_link.paid`, `payment.captured` | Payment → Paid; the payer becomes a contact tagged `member`; access granted (ends after the offer's access days, or never) |
| `payment.failed` | Attempt failed, with Razorpay's reason; no access. The link stays open; a later payment grants access |
| `refund.processed` | Refund counted; a full refund → Refunded, access revoked; a part refund → Part refunded, access kept |
| `payment_link.cancelled`, `payment_link.expired` | An unpaid link closes |
| anything else | Stored and skipped ("GrowthDesk doesn't use … events") |

A payment for a link GrowthDesk didn't make is skipped. The link's notes carry `growthdesk_payment` (Razorpay copies a
link's notes onto its payments); the link's `reference_id` is the same id.

## The access provider

| Setting | Effect |
| --- | --- |
| `Access__Workspaces__northpaw__WebhookUrl` empty | "GrowthDesk only": grants are recorded here; provider state Off |
| set | each grant and revoke is POSTed as JSON (`access.granted` / `access.revoked`, grant id, offer, name, email, ends at, reason, sample) |
| `Access__Workspaces__northpaw__WebhookSecret` | signs that body: `X-GrowthDesk-Signature` = HMAC-SHA256 hex |

A provider that is down doesn't undo access: the grant is kept with provider state Failed and a **Retry sync** button.
Day 23 (Zapier / Make) catches this webhook and turns it into "add member" / "remove member".

## Settings

| Setting | Where | Value |
| --- | --- | --- |
| `Razorpay__Accounts__northpaw__KeyId` | Render, `.env` (`RAZORPAY_KEY_ID`) | Test key id, `rzp_test_…` |
| `Razorpay__Accounts__northpaw__KeySecret` | Render, `.env` (`RAZORPAY_KEY_SECRET`) | Its secret |
| `Razorpay__Accounts__northpaw__WebhookSecret` | Render, `.env` (`RAZORPAY_WEBHOOK_SECRET`) | The secret typed when adding the webhook (not the key secret) |

Without keys, links can't be sent (the samples still work). Without the webhook secret, every Razorpay webhook is refused (401).

## API

| Method | Path | Who | What |
| --- | --- | --- | --- |
| GET | `/api/crm/w/{ws}/payments` | members | setup state, offers, payments, grants, the webhook log |
| POST | `/api/crm/w/{ws}/payments/offers` | managers | new offer: name, amount (₹1–₹50,000), access days (empty = until revoked) |
| PUT | `/api/crm/w/{ws}/payments/offers/{id}` | managers | the whole form, or `{ "active": false }` to pause |
| POST | `/api/crm/w/{ws}/payments/links` | managers | offer + name + email/phone → a Razorpay link, open 7 days |
| POST | `/api/crm/w/{ws}/payments/grants/{id}/revoke` | managers | revoke by hand, with a reason |
| POST | `/api/crm/w/{ws}/payments/grants/{id}/sync` | managers | tell the provider again |
| POST | `/api/crm/w/{ws}/payments/samples` | managers | `paid`, `failed`, `refund`, `duplicate`, through the real queue |
| POST | `/api/hooks/razorpay/{ws}` | Razorpay | signed webhook |

## Not in Day 22

Subscriptions (Razorpay plans that charge every month, where a failed renewal would end access) and disputes. A
failed payment here never grants access; it doesn't take back access that a successful payment gave.
