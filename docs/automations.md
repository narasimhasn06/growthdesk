# Automations: n8n, Zapier and Make (Day 23)

GrowthDesk talks to automation platforms through plain HTTP: it takes leads in on a keyed hook, and sends journey alerts
and access changes out as JSON. Moving a flow from n8n to Zapier or Make is therefore a URL change, not a code change.
Day 4 and Day 9 built two journeys in n8n; Day 23 builds the same two in Zapier and in Make, and compares what each costs.

The **Automations** page (menu, after Payments) shows the three flows for the workspace, which platform each one points
at (from its URL: n8n, Zapier, Make or another webhook), the hook URL for leads, the API sources and their last lead,
and a **Send a test** button for the two outgoing flows (managers only; the test is marked as a test).

| Flow | Direction | GrowthDesk side | Platform side |
| --- | --- | --- | --- |
| Leads in | In | `POST /api/hooks/{workspace}` with an API source's key in `X-GrowthDesk-Key` | Form trigger → map fields → HTTP POST |
| Journey alerts out | Out | A "tell the team" step POSTs the notice to `N8N_JOURNEY_WEBHOOK_URL` with `X-GrowthDesk-Key` | Webhook → check the key → email the owner |
| Access changes out | Out | Each grant and revoke POSTed to `Access__Workspaces__{ws}__WebhookUrl`, signed in `X-GrowthDesk-Signature` | Webhook → add or remove the member |

The setting keeps its Day 9 name (`N8N_JOURNEY_WEBHOOK_URL` / `Journeys__N8nWebhookUrl`), but it takes any platform's URL.

## Journey 1: leads in

What it does: a form submission (Tally, Typeform, Google Forms, a website form) becomes a contact and a lead in
GrowthDesk, de-duplicated and routed like every other source.

The body GrowthDesk takes (the "API" shape, Day 4):

```json
{ "name": "Asha Rao", "email": "asha@example.com", "phone": "+919800000000", "message": "2-bed in Marina",
  "tags": ["zapier"], "source": "Zapier form", "externalId": "submission-123" }
```

First, on **Intake › Sources**, add a source of kind **API** named "Zapier form" (and another, "Make form"). Copy its key
into your password manager; it is shown once.

**Zapier** (Zap: "GrowthDesk lead intake")
1. Trigger: your form app's "New submission" (or **Webhooks by Zapier › Catch Hook** for any form that can POST).
2. Action: **Webhooks by Zapier › Custom Request**. Method POST; URL: the hook URL from the Automations page
   (`https://growthdesk-ubvh.onrender.com/api/hooks/harbourline`); Data: the JSON above with the form's fields mapped in;
   Headers: `Content-Type: application/json` and `X-GrowthDesk-Key: <the source key>`.
3. Test the step: GrowthDesk answers 202, and the lead appears in Pipeline with the source "Zapier form".

**Make** (scenario: "GrowthDesk lead intake")
1. Trigger: your form app's "Watch responses" (or **Webhooks › Custom webhook**).
2. **HTTP › Make a request**: POST to the hook URL; header `X-GrowthDesk-Key`; body type Raw, content type JSON, the JSON
   above with the fields mapped in.
3. Run once; the lead appears with the source "Make form".

## Journey 2: journey alerts out

What it does: when a journey reaches a "tell the team" step (for example, a lead stuck in a stage for 3 days), the owner
gets an email.

What GrowthDesk sends (`POST`, header `X-GrowthDesk-Key: <N8N_JOURNEY_WEBHOOK_KEY>`):

```json
{ "workspace": "harbourline", "workspaceName": "Harbourline Estates", "journey": "Stuck in Viewing", "step": 2,
  "note": "No movement for 3 days", "contactFirstName": "Asha", "leadTitle": "2-bed in Marina", "stage": "Viewing",
  "ownerName": "Omar", "ownerEmail": "omar@example.com", "link": "https://growthdesk.narasimhasn.com/contacts/..." }
```

Only the contact's first name leaves the CRM; the link opens the contact for someone signed in.

**Zapier** (Zap: "GrowthDesk journey alerts")
1. Trigger: **Webhooks by Zapier › Catch Raw Hook** (raw, so the headers come through). Copy its URL.
2. **Filter by Zapier**: continue only if `Headers Http X Growthdesk Key` exactly matches the key. Anyone who learns the
   hook URL can post to it; the filter makes that do nothing.
3. **Email by Zapier › Send Outbound Email** (or Gmail): to `ownerEmail` (fallback: your team address); subject
   `{{workspaceName}}: {{note}}`; body as in the n8n workflow.

**Make** (scenario: "GrowthDesk journey alerts")
1. **Webhooks › Custom webhook**. In its advanced settings, add the key under **API keys**. Copy its URL.
2. No filter needed: for a Make hook GrowthDesk sends the key in `x-make-apikey` as well, and Make answers 401 to any
   request without it, so the scenario never runs for anyone else (and GrowthDesk shows **Failed**, not Notified). A filter
   on the headers array is fiddly in Make; the built-in check is simpler and stronger.
3. **Email › Send an email** (or Gmail) to `ownerEmail`, subject and body as above.

**Point GrowthDesk at it.** Locally in `.env`, or on Render as `Journeys__N8nWebhookUrl` and `Journeys__N8nWebhookKey`:
the Zapier or Make URL, and a key of at least 16 characters (the same one the filter checks). On the Automations page the
flow then shows **Zapier** (or **Make**) and **Ready**; **Send a test** sends a notice called "Test from GrowthDesk", and
an email arrives. Real journey steps follow the same way.

## Access changes out (optional)

Day 22's access provider: set `Access__Workspaces__northpaw__WebhookUrl` to a Zapier or Make catch hook (and
`WebhookSecret`). Each grant and revoke arrives as `{ "event": "access.granted" | "access.revoked", "grantId", "offer",
"name", "email", "endsAt", "reason", "sample", "at" }` with `X-GrowthDesk-Event`, `X-GrowthDesk-Delivery` (the same when it is sent again from the [War room](war-room.md)) and, with a
secret, `X-GrowthDesk-Signature` (HMAC-SHA256 hex of the body). A Router (Make) or Paths (Zapier) on `event` then adds or
removes the member in the course platform, or appends a row to a sheet for the demo. A Zapier filter can't check an HMAC;
treat the hook URL as a secret, or check the signature in a Code step.

## What each costs

Prices as listed on 21 Dec 2026, billed annually; check the pricing pages before quoting a client.

| | n8n | Zapier | Make |
| --- | --- | --- | --- |
| Free | Community Edition, self-hosted: no execution limit, you run the server | 100 tasks a month, two-step Zaps | 1,000 credits a month |
| First paid plan | Cloud Starter, €20 a month, 2,500 executions | Professional, from $19.99 a month, 750 tasks, multi-step | Core, about $9–12 a month, 10,000 credits |
| What is counted | One execution per run, however many steps | One task per action that runs (filters don't count) | One credit per module that runs, trigger included |
| Leads in, one run | 1 execution | 1 task | 2–3 credits |
| Journey alert, one run | 1 execution | 1 task | 2 credits |

**At GrowthDesk's demo volume** (say 300 leads, 100 journey alerts and 50 access changes a month, about 450 runs):

| | Runs counted as | Fits in |
| --- | --- | --- |
| n8n | 450 executions | Self-hosted: free (the server it already has); Cloud Starter |
| Zapier | about 450 tasks | Professional (750 tasks); the 100-task Free plan isn't enough, and multi-step Zaps need a paid plan |
| Make | about 1,100 credits | Core (10,000 credits); the 1,000-credit Free plan is just short |

**Which to pick for a client**
- **n8n** when someone can run a container (GrowthDesk already does), the volume is high or growing, or the data should
  stay on the client's server. Cheapest per run by far; the most technical to look after.
- **Zapier** when the client already uses it, or needs an app only Zapier connects; the easiest for a non-technical
  owner to change later. The most expensive per run.
- **Make** for visual, branching scenarios on a budget: far more runs per dollar than Zapier, friendlier than n8n.

Whatever the platform, GrowthDesk keeps the important rules itself (consent, de-duplication, the journey, the access
record), so the platform only moves data and can be swapped without losing anything.
