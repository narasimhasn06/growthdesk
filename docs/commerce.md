# Commerce: Shopify webhooks (Day 17), the Admin API (Day 18), lots and recall (Day 19), wholesale and reps (Day 20)

Northpaw Treats' Shopify store sends its orders, refunds, products and customers to GrowthDesk by webhook. Each
delivery is checked, stored once and applied by a worker that retries; the **Commerce** page shows the orders, the
products and a webhook log of every delivery. Why it is built this way: [ADR 0006](adr/0006-commerce-in-the-crm.md).

## The pipeline

1. Shopify posts to `https://<api>/api/hooks/shopify/northpaw` (live: `https://growthdesk-ubvh.onrender.com/api/hooks/shopify/northpaw`).
2. **Verify.** The raw body's HMAC-SHA256 with the store's signing secret must match `X-Shopify-Hmac-Sha256`
   (constant-time compare). No secret configured, no header or a wrong one: `401`. A store other than the connected
   one (`X-Shopify-Shop-Domain`): `403`.
3. **Store once.** The delivery is saved with its `X-Shopify-Webhook-Id`. The same id again answers `200 Duplicate`
   and is not stored. A topic GrowthDesk doesn't use is stored as Skipped and answered `200 Ignored`, so Shopify keeps
   the subscription.
4. **Answer.** `200 Queued` straight away; nothing slow happens inside the request.
5. **Apply.** The worker (woken at once, and every 10 seconds for retries) applies waiting deliveries, oldest store
   action first:

| Topic | What happens |
| --- | --- |
| `orders/create`, `orders/updated` (also `paid`, `cancelled`, `fulfilled`) | Order upserted with its lines, totals, discount codes and status; contact matched by email, then phone, or created (source Shopify, tag `customer`) |
| `refunds/create` | Refund added to its order once (by refund id); waits if the order hasn't arrived |
| `inventory_levels/update` (Day 18) | A variant's stock at the followed location; an older change, another location or an unknown item is Skipped |
| `products/create`, `products/update` | Product and variants upserted (SKU, price, stock); variants removed in the store are removed |
| `products/delete` | Marked deleted, kept for the order history |
| `customers/create`, `customers/update` | Contact matched or created; marketing consent recorded |

6. **Late updates.** An order or product update whose `updated_at` is older than the copy held is Skipped, so a
   delivery that arrives late never undoes a newer one.
7. **Failures.** A delivery that throws is Failed and tried again after 1 min, 5 min, 15 min, 1 h and 4 h. After 6
   attempts it is **Dead** and waits for a manager to press **Retry now** in the webhook log.

## Consent from Shopify

`email_marketing_consent` and `sms_marketing_consent` on the customer are recorded in the contact's consent history
(by "Shopify", with the field as evidence): `subscribed` grants, `unsubscribed` withdraws, anything else records
nothing. The Day 5 send check reads the same history, so a Shopify customer who didn't opt in is never sent marketing.

## Setting up the store (Northpaw)

1. Shopify admin for `northpaw-treats-demo.myshopify.com` → **Settings → Notifications → Webhooks**.
2. **Create webhook** for each of: Order creation, Order update, Refund create, Product creation, Product update,
   Product deletion, Customer creation, Customer update, and (Day 18) Inventory level update. Format **JSON**, URL as above, latest stable API version.
   If the admin's list names an event differently, pick the closest; refunds also arrive inside Order update.
3. Copy the secret under "Your webhooks will be signed with …". Put it on Render as
   `Shopify__Stores__northpaw__WebhookSecret` (and in `.env` as `SHOPIFY_WEBHOOK_SECRET` if you want real deliveries
   to verify locally too).
4. Use **… → Send test** on a webhook: it appears in the webhook log marked "Shopify test".

| Setting | Where | Value |
| --- | --- | --- |
| `Shopify__Stores__northpaw__WebhookSecret` | Render, `.env` (`SHOPIFY_WEBHOOK_SECRET`) | The store's signing secret |
| `Shopify__Stores__northpaw__Domain` | optional (`SHOPIFY_STORE_DOMAIN`) | `northpaw-treats-demo.myshopify.com` (the default) |
| `Commerce__PublicBaseUrl` | Render (`PUBLIC_WEBHOOK_BASE_URL` locally) | `https://growthdesk-ubvh.onrender.com`, so the page shows the right webhook URL |
| `Commerce__PollSeconds` | optional | Worker interval for retries, default 10; 0 switches the worker off (tests) |

## Samples

Managers can send sample deliveries from the Commerce page (`POST /api/crm/w/{ws}/commerce/samples`). They are shaped
like Shopify's and go through the same queue, duplicate check and worker; only the signature check is skipped, because
a signed-in manager sends them. Kinds: `catalog`, `order`, `duplicate`, `refund-first`, `older-update`, `unknown`.

## API

| Method | Path | Who |
| --- | --- | --- |
| POST | `/api/hooks/shopify/{ws}` | Shopify (signed) |
| GET | `/api/crm/w/{ws}/commerce` | Members: store, counts, webhook URL |
| PUT | `/api/crm/w/{ws}/commerce/store` | Managers: the myshopify.com address |
| GET | `/api/crm/w/{ws}/commerce/events?status=` and `/events/{id}` | Members: the webhook log, one delivery with its payload |
| POST | `/api/crm/w/{ws}/commerce/events/{id}/retry` | Managers: a Failed or Dead delivery |
| GET | `/api/crm/w/{ws}/commerce/orders`, `/orders/{id}`, `/products` | Members |
| POST | `/api/crm/w/{ws}/commerce/samples` | Managers |
| POST | `/api/crm/w/{ws}/commerce/sync` | Managers (Day 18): the store, its locations and catalogue through the Admin API |
| PUT | `/api/crm/w/{ws}/commerce/variants/{id}/stock` | Managers (Day 18): `{ quantity, requestId }`, set in the store |
| PUT | `/api/crm/w/{ws}/commerce/stock-alert` | Managers (Day 18): `{ lowStockAt }` |
| GET | `/api/crm/w/{ws}/commerce/lots?variantId=`, `/lots/{id}` | Members (Day 19): lots; one lot with its orders, customers and recall messages |
| POST | `/api/crm/w/{ws}/commerce/lots` | Managers (Day 19): receive a lot `{ variantId, code?, supplier, supplierRef?, receivedOn, bestBefore?, quantity, notes?, addToStock }` |
| POST | `/api/crm/w/{ws}/commerce/lots/samples` | Managers (Day 19): two lots per sample-catalogue variant, once a day |
| POST | `/api/crm/w/{ws}/commerce/lots/{id}/recall` | Managers (Day 19): `{ reason }`; stops the lot being used and alerts the team |
| POST | `/api/crm/w/{ws}/commerce/lots/{id}/notify` | Managers (Day 19): `{ channel: Email or Sms, subject?, message? }`, through the send check |
| GET | `/api/crm/w/{ws}/commerce/reps`, `/commissions?repId=&status=` | Members (Day 20): reps with their link and totals; commissions |
| POST, PUT | `/api/crm/w/{ws}/commerce/reps`, `/reps/{id}` | Managers (Day 20): `{ name, email?, code, commissionPercent, active? }` |
| POST | `/api/crm/w/{ws}/commerce/commissions/pay` | Managers (Day 20): `{ ids }`; Pending ones become Paid |
| GET | `/api/crm/w/{ws}/commerce/wholesale`, `/wholesale/candidates` | Members; candidates for managers (Day 20) |
| POST, PUT | `/api/crm/w/{ws}/commerce/wholesale`, `/wholesale/{id}` | Managers (Day 20): `{ contactId, businessName, repId?, reorderEveryDays?, terms?, notes?, active? }` |
| POST | `/api/crm/w/{ws}/commerce/wholesale/check` | Managers (Day 20): the reorder alert now (it also runs every hour) |
| POST | `/api/crm/w/{ws}/commerce/wholesale/{id}/remind` | Managers (Day 20): `{ channel, message? }`, through the send check |
| POST | `/api/crm/w/{ws}/commerce/wholesale/samples` | Managers (Day 20): two reps, two trade buyers and their orders |
| GET | `/api/crm/w/{ws}/commerce/suggestions` | Members (Day 21): discount suggestions, newest first, with the orders that used each code |
| POST | `/api/crm/w/{ws}/commerce/suggestions/find` | Managers (Day 21): look for new suggestions now (also runs once a day) |
| POST | `/api/crm/w/{ws}/commerce/suggestions/samples` | Managers (Day 21): three sample suggestions on the sample catalogue (never sent to Shopify) |
| POST | `/api/crm/w/{ws}/commerce/suggestions/{id}/approve` | Managers (Day 21): `{percent?, days?, code?}`; creates the code in Shopify through the Admin API, or marks it to be created by hand |
| POST | `/api/crm/w/{ws}/commerce/suggestions/{id}/reject` | Managers (Day 21): `{note?}`; the product rests for 14 days |

The webhook route has no tighter rate limit than the general one (Shopify sends from shared addresses), like the
partner webhooks on `/api/channels/hooks`.

## The Admin API (Day 18)

Webhooks tell GrowthDesk what changes; the Admin API (GraphQL, version `2026-10`) lets it ask and act:

- **Sync** reads the store's name, currency and active locations, then the whole catalogue (50 products a page, up to
  500), with each variant's SKU, price, inventory item and stock. Products are upserted the same way the webhooks do,
  so a second sync changes nothing. Use it on first connection, after a gap, or when stock looks wrong.
- **Set stock** (`inventorySetQuantities`, "available", reason "correction") at the first active location. It sends
  `changeFromQuantity` = the level GrowthDesk shows, so Shopify refuses (`CHANGE_FROM_QUANTITY_STALE`, shown as 409)
  if a sale or an edit changed it meanwhile; press Sync and try again. Each request carries an idempotency key, so a
  double click or a retry changes the stock once. With more than one location the check is skipped (the level held is a
  total). Sample products aren't in the store and can't be set.
- **Low stock**: a variant at or below the workspace's level (10 by default, set on the Commerce page) is flagged on
  the Products tab and counted in the "low on stock" chip; the stock webhook's note says when an item drops to it.
- **Currencies**: prices and the store's totals are in the store's own currency once Sync has read it. Orders keep
  their own currency, and "net in 30 days" is one total per currency, never rupees added to dollars.
- **Refunded lines**: each order line keeps `current_quantity` (what is left after refunds and edits). Item counts use
  it; a fully refunded line shows as removed.

How GrowthDesk gets a token: since 1 January 2026 a new app can't be made in the store admin. The app is made in the
**Dev Dashboard** (dev.shopify.com) with the scopes `read_products`, `read_inventory`, `write_inventory` and
`read_locations`, a version released and the app installed on the store. GrowthDesk posts its client id and secret to
`https://{store}/admin/oauth/access_token` (client credentials grant) and gets a token for 24 hours, kept in memory and
renewed 5 minutes before it ends or when Shopify refuses it. This works only for a store in the same Dev Dashboard
organisation as the app (a dev store made there); a client's store would use the authorization code grant instead.

| Setting | Where | Value |
| --- | --- | --- |
| `Shopify__Stores__northpaw__ClientId` | Render, `.env` (`SHOPIFY_CLIENT_ID`) | The Dev Dashboard app's Client ID |
| `Shopify__Stores__northpaw__ClientSecret` | Render, `.env` (`SHOPIFY_CLIENT_SECRET`) | Its Client secret |
| `Shopify__Stores__northpaw__AdminToken` | optional (`SHOPIFY_ADMIN_API_TOKEN`) | Only an older admin-made app's fixed `shpat_` token; used instead of the two above |

Without credentials the Commerce page says "Admin API Not set up" and the webhooks carry on as before.

## Lots and recall (Day 19)

A **lot** is one supplier batch of one variant: a lot number (typed, or the SKU and the day received, such as
`NP-SAL-200-261220`), the supplier and their own batch number, the day received, an optional best-before date and the
quantity. Receiving a lot can also add it to the store's stock through the Admin API, guarded the Day 18 way (only if the
store still has the level GrowthDesk last saw). Sample products aren't in the store, so their lots are recorded only.

**Allocation, first expiry first.** When an order arrives or changes, each line holds exactly what is left on it:

| What happens | Lots |
| --- | --- |
| New order | Units taken from the active lot with the earliest best-before date (no date goes last), then the oldest received; a lot past its date on the order's day is never used |
| The same order again | Nothing changes |
| A refund or an edit lowers a line | The newest allocation gives units back first, so the earliest-expiring lot keeps what it sent |
| Cancelled, or a line removed | Every unit goes back |
| More ordered than the lots hold | The rest is noted on the delivery ("7 not from a recorded lot"), never invented |

The delivery's note in the webhook log lists the lots used (`lots NP-SAL-200-261220 x3`), and the order's lines show them.
A product with no lots recorded is not affected. The webhook worker applies one delivery at a time, so two orders never
take the same units.

**The trace.** A lot's panel on the Lots tab lists every order that took from it, with the customer, their email and
phone. A lot reads **Active**, **Used up**, **Expired** (past best before) or **Recalled**.

**Recall.** A manager recalls a lot with a reason. It is never allocated again, the team alert goes out (Telegram, Slack,
as Day 14 set up), and the audit log records it. The customers are then messaged in a second step, after the wording is
checked: one message per customer (their orders listed), by email or SMS, with `{first_name}`, `{product}`, `{lot}`,
`{order}` and `{best_before}` filled in.

Each message goes through the send check like any other (Day 5): no address or withdrawn consent blocks it, no consent
record blocks it unless the customer wrote in the last 24 hours, and SMS waits for texting hours. The verdict for each
customer (Queued, Deferred or Blocked, with the reason) is kept on the lot, and a customer already queued or waiting on a
channel isn't sent it twice. **The limit:** a recall is a safety notice, but the send check has no separate consent for
it, so a customer with no consent on record is blocked. The panel says so and lists their email and phone, so the team
reaches them another way (a call, or the store's own order email). A per-purpose consent for safety notices is a later
change, not something to switch off.

## Wholesale and reps (Day 20)

**Reps.** A rep has a code, which is a discount code in the store (create it in Shopify admin → Discounts with the same
name: RIYA10), and a commission rate from 0 to 50 percent. The Reps tab shows each rep's store link,
`https://<store>/discount/RIYA10?redirect=/`, as text and as a QR code to print or download: opening it applies the code
at checkout. GrowthDesk doesn't make the discount in Shopify; if the code isn't there, the link opens the store without it.

**Who an order credits.** When an order arrives or changes:

| Order | Commission |
| --- | --- |
| Uses a rep's code (any case) | That rep, "code RIYA10"; a code comes before an account |
| From a wholesale account with a rep | The account's rep, "account" |
| A refund or an edit | Re-worked on the goods left (see below) while Pending |
| Cancelled, or no longer credits a rep | Void, at 0 |
| Already Paid | Never changed; the new amount it would earn is noted for the team |

A commission keeps the rate the rep had when the order arrived; a new rate applies to new orders. A manager marks
Pending commissions Paid in bulk on the Reps tab.

**Goods only (Day 23).** Commissions, rep totals, discount results and the "goods sold in 30 days" figure count goods:
the order's subtotal after discounts, before shipping and tax, less the goods refunded. Shipping is the courier's money,
not something a rep or a code sold. A refund's goods come from its refund line items; a shipping-only refund leaves goods
(and the commission) alone. An order row still shows what the customer paid in total, with the goods under it when they
differ. Orders from before Day 23 count their refunds as goods, up to the subtotal. Paid commissions stay as they were.

**Wholesale accounts.** A customer who buys for a business (a pet shop, a groomer) is marked as a wholesale account with
a business name, terms, a rep, and a reorder rhythm: set by hand in days, or learned as the median of the last five gaps
between their order days (two order days or more). The account reads No orders, Learning, Ok, Due soon (3 days or
less), Due today or Overdue.

**Reorder alerts.** Every hour (Wholesale:PollSeconds, 3600; 0 switches it off) GrowthDesk checks each workspace with
wholesale accounts and sends one team alert listing the accounts that fell due, once per due date. "Check reorders now"
runs the same check. From an account's panel, a manager can send the buyer a reminder by email or SMS through the send
check, as Day 19's recall messages go.

**Samples.** "Sample wholesale" adds reps Riya Sharma (RIYA10, 10%) and Dev Rao (DEV8, 8%), Harbour Pet Supplies (orders
44, 30 and 16 days ago: learned every 14 days, 2 days late, rep Riya, email consent given) and Paws & Co Grooming (every
30 days set by hand, last order 10 days ago, rep Dev, no consent), and a shop order with code DEV8. Pressing it again adds
only another DEV8 order.

## AI discount suggestions (Day 21)

GrowthDesk looks at every active product with tracked stock (once a day, `Discounts:PollSeconds`, default 86400; and on
**Find suggestions now**): its stock, the units sold in the last 30 days and the 30 before (cancelled orders left out, refunds
taken off), and the units in active lots whose best-before date is within 30 days. The rules (`Commerce/DiscountRules.cs`)
suggest at most one code per product:

| Kind | When | Percent | Runs |
|---|---|---|---|
| Expiring ("Clear before best-before") | At least 5 units in lots won't sell before the date at the current pace, and the date is 4 or more days away | 15%, 20% when 30% or more is left over, 25% when 60% or more | Up to 14 days, ending 2 days before the date |
| Overstock | 30 or more in stock and 90 or more days of stock at the current pace | 10%, 15% from 180 days or with no sales | 14 days (up to 30) |
| Slowing | At least 10 sold in the 30 days before, at most half that in the last 30, and more than twice the low-stock line in stock | 10% | 7 days (up to 30) |

Guardrails: a product at or below the low-stock line is never discounted for overstock or slowing sales (stock about to expire
still is, as it is lost otherwise); no suggestion goes above `Discounts:MaxPercent` (default 30%); a product with a suggestion
waiting or running gets no other, and one turned down rests for 14 days; a run makes at most 5, most stock at risk first.

With AI on (and under the shared hourly cap), `DiscountWriter` sends the model the product's name and numbers only (no customer
data) and it writes the reason for the team and the line for customers, and may move the percentage by up to 5 points and shorten
the run; its answer is clamped to those limits, and the code is always put in the customer line. Otherwise the rules word it.
Each suggestion records who wrote it, the model, tokens and estimated cost, and why the rules wrote it when they did.

Nothing reaches the store until a manager approves. They may change the percentage (5 to 30), the days (up to the suggestion's
limit) and the code. On approval GrowthDesk creates an "amount off products" code for that one product in Shopify through the
Admin API (`discountCodeBasicCreate`; the app needs the **write_discounts** scope). Without the Admin API, or for a sample, it is
marked **Create by hand** with a link to the store's Discounts page. If Shopify refuses (a code already taken, a missing scope),
the suggestion stays waiting with Shopify's reason. The list shows, for each code, the orders that used it since it started,
their sales after refunds and the discount they got.

**Sample suggestions** adds the sample catalogue if it isn't there and gives its four products made-up sales and lots: Salmon
Crunch Bites gets a 25% clearance (60 near their date, about 7 will sell), Peanut Butter Pup Cookies 15% for overstock (220 in
stock, 4 sold), Chicken Jerky Strips 10% for slowing sales (30 sold, then 12), and Calming Chamomile Chews none, as it is low
on stock. Samples are never sent to Shopify.

