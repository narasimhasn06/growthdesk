# ADR 0006: Commerce lives in the CRM service; Shopify webhooks go through a stored queue

Date: 20 Dec 2026 (Day 17). Status: accepted.

## Context

Phase 3 brings Northpaw Treats' Shopify store into GrowthDesk: orders, refunds, products and customers, then stock by
location, lots and recall, wholesale reorders, AI discount suggestions and payment-driven access. ADR 0001 planned a
separate Commerce service. The live API runs as one Render free instance (512 MB) that already holds three .NET
processes (gateway, CRM, Messaging). The jobs behind Phase 3 (#1, #11) ask for webhooks that "never process an event
twice" and "retry instead of losing data".

## Decision

1. Commerce is its own area inside the CRM service: its own folder (`Commerce/`), its own tables (`commerce_events`,
   `orders`, `order_lines`, `products`, `product_variants`) and its own endpoints, but the CRM's process and database
   context. Orders link to contacts by a foreign key, and marketing consent from Shopify lands in the same consent
   history the send check reads. A fourth process would not fit the free instance.
2. Shopify webhooks arrive at `POST /api/hooks/shopify/{workspace}`. The raw body is checked against the store's
   signing secret (HMAC-SHA256, base64, constant-time compare) before anything is read, and the store domain must be
   the one connected to the workspace.
3. A verified delivery is stored once, keyed by `X-Shopify-Webhook-Id` (a unique index, so two copies arriving at the
   same moment still give one row), and answered 200 at once. Shopify expects a quick answer and removes an address
   that keeps failing.
4. A worker applies stored deliveries, oldest store action first, each in its own scope. Every step is an upsert by
   the store's own id, so applying a delivery twice changes nothing. An update whose `updated_at` is older than the
   copy held is skipped, because Shopify does not promise order.
5. A delivery that fails is tried again after 1 minute, 5 minutes, 15 minutes, 1 hour and 4 hours; after 6 attempts it
   is marked Dead and waits for a manager's Retry. A refund that arrives before its order is the everyday case: it
   waits and lands once the order is there.
6. The signing secret lives in configuration (`Shopify__Stores__{slug}__WebhookSecret`), not in the database, like the
   other partner secrets.

## Consequences

- One webhook log shows every delivery, its status, attempts, note and payload; nothing Shopify sends is lost even
  when applying it fails.
- The pipeline is ready for the Admin API token (Day 18) and for the other Phase 3 topics without a new service.
- If commerce outgrows the CRM process, the `Commerce/` folder and its tables move to their own service as ADR 0001
  planned; nothing outside it reads those tables except through the order-to-contact link.

## Alternatives considered

| Option | Why not now |
| --- | --- |
| A separate Commerce service | A fourth .NET process won't fit Render's free 512 MB instance |
| Apply the webhook inside the request | A slow or failing step makes Shopify retry and, after repeated failures, delete the subscription |
| Shopify's Pub/Sub or EventBridge delivery | Needs a cloud account and adds a hop the demo doesn't need; HTTPS shows the verification work the jobs ask about |
| n8n receives the webhooks | Fine for alerts, but idempotent upserts and retries with a dead-letter state belong next to the data |
