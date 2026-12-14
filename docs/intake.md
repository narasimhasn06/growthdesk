# Lead intake (Day 4)

Every outside lead takes one path, whatever sent it: a website form, a quiz, Zillow, a Meta lead ad,
n8n or a CSV import.

```
sender ──POST /api/hooks/{workspace} + X-GrowthDesk-Key──▶ gateway (no sign-in on this path)
       ──▶ CRM: find the source by its key ─▶ adapter for the source's kind ─▶ IntakeService ─▶ intake log
```

IntakeService:

1. **Rejects** spam (honeypot field `_gotcha`, `hp` or `honeypot` filled in) and leads with no usable email or phone.
2. **Normalises** the email (trim, lower case) and the phone to E.164 (`07700 900101` in a GB workspace →
   `+447700900101`). Numbers with `+` or `00` are international; others are read in the workspace's phone country.
3. **Ignores retries**: a second delivery with the same external id (`submissionId`, Zillow `leadId`, Meta `leadgen_id`)
   from the same source is a **Duplicate** and returns the first result.
4. **De-duplicates**: the same email or phone anywhere in the workspace is the same person, so the lead
   **merges** into that contact (blank fields filled, tags added, nothing overwritten).
5. If that contact has an **open lead in the same pipeline**, the new enquiry is added to that lead's notes;
   otherwise a new lead starts in the first open stage (or the `stage` named in the payload).
6. **Routing** for a new lead: the member named in `assignTo` (API and CSV only) → whoever already works this
   contact → the next seat in **round robin** (the seat that has waited longest) → nobody, if routing is Manual.
7. Writes one row to the **intake log** (outcome, ids, a summary without personal data) and one audit entry.

Steps 3 to 7 run under a per-workspace Postgres advisory lock, so two copies of one lead arriving together
can't create two contacts.

## Sources and keys

A manager adds a source on the Intake page (kind, name, pipeline, tags). The key (`gdk_…`) is shown **once**;
only its SHA-256 hash is stored. "New key" replaces it at once. Send the key as the `X-GrowthDesk-Key`
header, or as `?key=` for senders that can't set headers. A key from another workspace gets 401, like a wrong key.

| Kind | Channel | Contact source label | Auto tag |
|---|---|---|---|
| WebForm | form | Website form | web-form |
| Quiz | quiz | the quiz name | quiz |
| Zillow (simulated) | zillow | Zillow | zillow |
| MetaLeadAd (simulated) | meta | Meta lead ad | meta-ad |
| Api (n8n) | api | `source` from the payload, else API | api |

Answers: `202 {"results":[{"eventId","outcome","reason","contactId","leadId","assignedTo"}]}`;
401 wrong key, 403 source switched off, 404 unknown workspace, 400 not JSON, 413 over 64 KB.

## Payloads

Field names match without regard to case, spaces, `-` or `_` (`firstName`, `first_name`, `First name`).

**Website form / API** (`application/json`, or url-encoded fields from a plain HTML form)

```json
{ "firstName": "Nina", "lastName": "Brooks", "email": "nina.brooks@example.com", "phone": "07700 900150",
  "message": "I'd like a valuation", "tags": ["website"], "utm_source": "google", "submissionId": "f-123" }
```

Also read: `name`/`fullName`, `company`, `title`, `value`/`budget`, `pipeline`, `stage`; API only: `source`, `assignTo`.

**Quiz** — the form fields plus `quiz`, `result`, `score` and `answers` (an object, or a list of
`{question, answer}`). Answers go into the lead notes; the title is `quiz: result`.

**Zillow (simulated)** — `leadId`, `leadType` (Buyer, Seller, Renter), `contact {name, email, phone}`, `message`,
`property {address, price, listingId}`.

**Meta lead ad (simulated)** — the webhook envelope `{"object":"page","entry":[{"changes":[{"field":"leadgen",
"value":{"leadgen_id", "form_name", "ad_name", "field_data":[{"name":"email","values":["…"]}]}}]}]}`, or a Graph
API lead object with `field_data`. Meta's real webhook sends only `leadgen_id`; fetching the details from the
Graph API needs the page token and comes with the Meta work on Day 6. `GET /api/hooks/{ws}?hub.mode=subscribe
&hub.verify_token={key}&hub.challenge=…` answers Meta's subscription check for a MetaLeadAd source.

The Intake page's **Send a sample** button runs a fixed sample for each kind (in `Intake/SamplePayloads.cs`)
through the same path. Send it twice to see de-duplication.

## CSV import

Contacts page → Import CSV (managers). Up to 1,000 rows and 1 MB, comma or semicolon separated. Columns are matched
by header, including a Follow Up Boss people export (`Email 1`, `Phone 1`, `Stage`, `Lead Source`, `Assigned To`,
`Background`) and a Google Contacts export (`E-mail 1 - Value`). The preview (dry run) saves nothing and shows each
row as New, Merge or Skip; Import runs every row through IntakeService, so rows de-duplicate against the workspace
and against each other.

## n8n

`compose.yaml` runs n8n at http://localhost:5680. `n8n/workflows/` holds:

- **growthdesk-lead-intake.json** — Webhook `POST /webhook/growthdesk-lead` → Code (maps any form's field names) →
  HTTP Request to `http://gateway:8080/api/hooks/{workspace}` with a Header Auth credential holding an **Api** source
  key (3 tries, safe because retries de-duplicate) → answers the form with GrowthDesk's result.
- **growthdesk-error-handler.json** — Error Trigger → email to ops@growthdesk.local through Mailpit. Set it as the
  intake workflow's error workflow.

## Workspace settings

Intake page → Routing and phone numbers: the phone country (GB, US, CA, AE, IN, IE, AU) and routing
(round robin between seats, or Manual). Day 4's start-up step set Harbourline GB, Northpaw US, Falcon AE, round
robin on for all three, and rewrote the stored phones as E.164.
