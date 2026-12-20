# Commerce: Shopify webhooks (Day 17) and the Admin API (Day 18)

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

