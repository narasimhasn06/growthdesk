# Changelog

GrowthDesk is built in phases. Each phase ends with a release; Phases 4 and 5 share one walkthrough video and case study
update, which came with v5.0.0.

## v5.0.0, 31 Dec 2026: Phase 5, content, growth and handover (Days 33–38)

Phase 5 plans and checks a business's posts, cuts clips from its long videos, reads its website and its competitors, shows what
is broken in one place, and takes a new client from the first call to the handover. It completes the plan: five phases in 38
planned days, from what 11 job posts ask for.

### Added
- **Content calendar (Day 33).** A weekly rhythm for each workspace; "Plan this week" makes a draft for every slot, with a caption in
  English or Arabic and a shot-by-shot script for videos. Fixed rules and the checker hold back prices, offers and promises that aren't in
  the facts about the business. A manager approves; GrowthDesk posts nothing itself. [docs/content.md](docs/content.md),
  [ADR 0016](docs/adr/0016-content-is-approved-and-posted-by-people.md)
- **Short clips from a long video (Day 34).** The AI reads a video's subtitles and chooses three to five moments of whole sentences, each with a
  hook and a caption that may say no more than the clip does. A manager approves; a Python script on the PC cuts them on the real pauses, upright,
  with captions word by word, even loudness and a check of every file; with a focus file a camera follows the voice over the picture. [docs/clips.md](docs/clips.md),
  [ADR 0017](docs/adr/0017-clips-are-chosen-here-and-cut-on-the-pc.md)

- **Website check and competitors (Day 35).** GrowthDesk reads up to ten public pages of a website and lists what keeps it from being found, each finding
  with its page and the words or number behind it, and what is new or fixed since the last check; the AI suggests titles and descriptions. A weekly
  summary says what changed on competitors' pages: every point quotes a line that the code has looked up. The reader keeps to robots.txt and
  connects only to public addresses. [docs/research.md](docs/research.md), [ADR 0018](docs/adr/0018-code-finds-and-the-ai-words.md)
- **War room (Day 36).** One page for what is broken: failed Shopify and Razorpay deliveries, access changes and journey alerts, each with a
  replay that can't happen twice; Pause and Resume for every automation, with a reason; and an incident log that opens by itself when
  something fails for good, tells the team once, and is closed with the cause. [docs/war-room.md](docs/war-room.md),
  [ADR 0019](docs/adr/0019-a-pause-says-what-happens-to-what-waits.md)
- **Client packs (Day 37).** One client from the first call to the handover: 28 questions, six stacks compared by fixed rules that name the answer
  behind each reason, the monthly cost line by line with the source and date of every price, a handover checklist, and a report to print or save
  as PDF. A price that isn't known is shown as missing. [docs/client-packs.md](docs/client-packs.md),
  [ADR 0020](docs/adr/0020-rules-compare-and-prices-have-a-date.md)

### Changed
- **Failed journey alerts and access changes carry a stable `X-GrowthDesk-Delivery` (Day 36),** the same on a replay, so a workflow can leave
  out one that it has seen. A payment that is applied again names the same access grant.
- **The menu on a phone (Day 35).** Four pages and **More**, instead of 18 entries that nobody could read.

### Numbers
- 970 .NET tests, 262 Python tests and 30 Playwright end-to-end tests in six CI jobs; 22 more tests for the clip maker run on the PC.
- Five database migrations, all in the CRM (Day33Content to Day37ClientPacks).
- Live: a sample store delivery that had failed for good was replayed and applied once, and its incident was closed with the cause; three clips
  were cut from the Phase 3 walkthrough.

### Known limits
- GrowthDesk posts nothing itself: a person copies the approved post or uploads the clip. Clips are cut on a PC with ffmpeg, not on the server.
- The competitors in the demo are invented, like the three businesses; real websites go through the same steps.
- GoHighLevel is compared from its public price and help pages; nobody has tried it out for this. The WhatsApp prices are second-hand.
- WhatsApp messages still can't go out: Meta wants the business verified first. Incoming ones work.

## v4.0.0, 29 Dec 2026: Phase 4, AI agent team, Python service and MCP (Days 24–32)

Phase 4 adds a Python service with a team of AI agents that a second model checks, one switch stops and logged scores
measure; GrowthDesk's own tools inside Claude; and an executive assistant for the business owner.

### Added
- **Python agents service (Day 24).** A FastAPI service behind the same gateway: it needs the gateway's key and the
  user's own token, asks the CRM as that user, and makes one AI test call with its tokens and cost. An Agents page, 32
  pytest tests and a CI job. [docs/agents.md](docs/agents.md), [ADR 0007](docs/adr/0007-python-agents-service.md)
- **Knowledge base and document search (Day 25).** Documents for each workspace, split into passages and searched by meaning
  (Gemini embeddings in pgvector) and by words; answers name their passages and are held back when a figure can't be traced.
  Nine demo documents, one in Arabic. [docs/knowledge.md](docs/knowledge.md),
  [ADR 0008](docs/adr/0008-knowledge-base-in-postgres.md)
- **Agent team (Day 26).** A LangGraph manager hands a task to triage, research and reporting agents and writes one answer.
  The agents only read, customers' names stay out of the prompts, figures are checked against the facts, and every action is
  logged with its tokens and cost. [docs/agent-team.md](docs/agent-team.md),
  [ADR 0009](docs/adr/0009-agent-team-with-langgraph.md)
- **The checker (Day 27).** A second model compares every suggested reply, call follow-up and agent text with the
  evidence before it waits for approval or is shown: invented facts and numbers, promises, advice, things that weren't done.
  A mistake is held back with its reason. [docs/checker.md](docs/checker.md),
  [ADR 0010](docs/adr/0010-a-second-model-checks.md)
- **Autonomy and the stop switch (Day 28).** Each agent acts alone, asks first or only reads: missing suggested replies, a
  report for the team, a question the documents don't answer. One switch ends the running task and blocks new ones; the team
  is told about failures. No agent writes to a customer. [docs/autonomy.md](docs/autonomy.md),
  [ADR 0011](docs/adr/0011-autonomy-and-the-stop-switch.md)
- **Improvement loop (Day 29).** The Agents page shows what became of the agents' work: replies used, edited or turned down, and
  the customers' answers, bookings and sales after them. 51 made-up cases score the six prompts from 0 to 100; CI refuses a
  changed prompt without a logged score before and after, and a weekly run asks the real model.
  [docs/improvement.md](docs/improvement.md), [ADR 0012](docs/adr/0012-scores-and-measured-prompts.md)
- **GrowthDesk in Claude (Day 30).** An MCP server with seven tools: search contacts, read a contact and its conversation, add a
  note, move a lead, draft a message. Claude signs in with OAuth as the user, for one workspace, read-only or with changes, and
  can be disconnected at once. It can't send: drafts wait for approval. Also new: notes on a contact, and a Claude skill.
  [docs/mcp.md](docs/mcp.md), [ADR 0013](docs/adr/0013-claude-through-mcp.md)
- **Executive assistant, part 1 (Day 31).** A morning briefing for the team by Telegram and email: today's events, who waits, who
  to call first, yesterday and the shop. The AI writes the opening lines from counts only, and an invented figure is thrown away.
  The team's own events next to the bookings, and one reminder an hour before each. [docs/assistant.md](docs/assistant.md),
  [ADR 0014](docs/adr/0014-the-assistant-in-the-crm.md)
- **Executive assistant, part 2 (Day 32).** A voice note to the GrowthDesk bot becomes an Asana task: Gemini writes it down and
  picks out the task and the date, and the bot answers with what it understood. A weekly finance report from Zoho Books, read
  only and without AI: invoiced, received, spent, overdue and due soon. Both for managers only.
  [docs/assistant.md](docs/assistant.md), [ADR 0015](docs/adr/0015-voice-notes-and-the-books.md)

### Fixed
- The services no longer log the addresses they call: Telegram's hold the bot's token (Day 32).
- The weekly evaluation accepts "No holiday result is available" as saying that a part has no result (Day 31).
- When the checker's answer can't be read, the main model checks instead of nobody, in the CRM and for the agents (Day 29).
- The agents' numbers say "Conversations now: 14 open" instead of "Inbox now", which reports turned into 14 inboxes
  (Day 29).
- The CRM's AI calls try a busy model again, as the Python agents do, before falling back to keyword rules (Day 27).
- AI cost estimates use each model's current list price; the Gemini one was too low by a factor of three to six (Day 27).

### Changed
- Postgres in Docker and in the agents CI job is the pgvector build of the same Postgres 17.

### Numbers
- 682 .NET tests, 262 Python tests and 18 Playwright end-to-end tests; six CI jobs.
- Nine database migrations: four in the CRM (Day27Checker to Day32VoiceFinance), one in the gateway (Day30Connections) and
  four in the agents service.
- 51 evaluation cases score the six measured prompts.
- Live: the finance report matched figures worked out by hand from the test books, and a Telegram voice note became one
  Asana task with the right date.

### Known limits
- The assistant works with one Telegram bot, one Asana project and one set of books, all for Harbourline Estates. The books
  are a Zoho Books test organisation in rupees.
- A time of day said in a voice note doesn't reach the Asana due date, which holds the date only.
- WhatsApp messages can't go out yet: Meta wants the business verified first. Incoming ones work.

## v3.0.0, 21 Dec 2026: Phase 3, commerce and payments (Days 17–23)

Phase 3 answers the commerce jobs for Northpaw Treats, a pet-treat brand on a Shopify development store: orders and
stock from Shopify, lot tracking and recall, wholesale accounts and reps, AI discount suggestions, payments that grant
course access, and the automation flows in n8n, Zapier and Make.

### Added
- **Shopify webhook pipeline (Day 17).** Signed webhooks for orders, refunds, products and customers, stored once by
  delivery id, answered at once and applied by a worker; retries after 1, 5 and 15 minutes, 1 and 4 hours, then Dead with
  a Retry button. [docs/commerce.md](docs/commerce.md)
- **Shopify Admin API (Day 18).** Sync of products and stock, stock changes with a stale check and an idempotency key,
  low-stock alerts.
- **Lots and recall (Day 19).** Lots with best-before dates, first-expiry-first allocation of every order line, trace
  from a lot to its customers, and a recall that tells them through the consent check.
- **Wholesale and reps (Day 20).** Wholesale accounts with a learned reorder rhythm and reminders; sales reps with codes,
  store links and QR codes; commissions that follow refunds and stay put once paid.
- **AI discount suggestions (Day 21).** Rules find slow stock, expiring lots and falling sales; the AI writes the pitch;
  a manager approves, and GrowthDesk makes the Shopify discount code and counts its orders.
- **Payments and access (Day 22).** Razorpay payment links (test mode); signed webhooks through the same queue; a paid
  link grants access, a full refund revokes it, a failed attempt grants nothing; an access provider that stands in for
  Kajabi, Skool or Whop. [docs/payments.md](docs/payments.md)
- **Automations (Day 23).** The lead-intake and journey-alert flows built in Zapier and Make as well as n8n, with a cost
  comparison; an Automations page with each flow's platform and a test send. [docs/automations.md](docs/automations.md)
  For a Make hook the journey alert also carries the key in `x-make-apikey`, so Make's own webhook API key check guards it.

### Changed
- Sales, discount results and rep commissions count **goods only**: the subtotal after discounts, less goods refunded;
  shipping and tax are left out, and a shipping-only refund leaves a commission alone. Paid commissions are unchanged.
- Journey alerts name the platform they went through (n8n, Zapier or Make) instead of always "n8n".

### Numbers
- 531 .NET tests; eight database migrations (Day17Commerce to Day23PendingCommissionGoods, the last a one-time data fix that puts pending commissions on goods).
- Live: a Shopify order with the AI-suggested code SAVE-MINIMAL was counted with its discount; a Razorpay test payment
  granted access and its full refund revoked it, both through signed webhooks.

## v2.0.0, 17 Dec 2026: Phase 2, AI conversations and voice (Days 10–16)

Phase 2 answers the conversation and voice jobs: a bilingual bot, an AI that qualifies leads by text, missed-call
text-back, and an AI receptionist that books valuations and leaves the team a summary of every call.

### Added
- **Bilingual menu bot (Day 10).** WhatsApp and Telegram menu in Arabic and English for Falcon Sports Academy:
  registration, renewal, prices, or "talk to staff". Fixed answers, not AI; two unclear replies hand the chat to a
  person and pause the bot. [docs/bot.md](docs/bot.md)
- **AI texter (Day 11).** New Harbourline leads are asked three questions by text (when, budget, area), skipping
  any the form already answered. The AI only reads replies; every text it sends is a fixed sentence. Prices, legal or
  safety words, an upset reply or two unclear answers hand the lead to the team with an alert.
  [docs/texter.md](docs/texter.md)
- **Missed-call text-back (Day 12).** A call rings the team's phone first; if nobody answers, the caller gets one
  text inside texting hours, the call is logged on the contact, and the team gets an alert. [docs/calls.md](docs/calls.md)
- **Voice booking agent (Day 13).** An ElevenLabs AI receptionist says the call is recorded, looks the caller up,
  offers free valuation times from GrowthDesk's diary, and books or cancels. Bookings page, confirmation texts,
  Telegram alerts. [docs/voice.md](docs/voice.md)
- **Call summaries and the call list (Day 14).** ElevenLabs' signed post-call webhook files every call with an AI
  summary, up to four action items, interest and timeframe, and a follow-up draft (email or SMS) in the approval
  queue. A prioritised call list goes out each morning by email and Telegram and shows on the dashboard.
- **Hardening (Day 15).** Rate limits on every public route; AI tokens and estimated cost recorded per call; the
  reason shown whenever the rules wrote a summary; a rules-only baseline for the evaluation set; Playwright end-to-end
  tests in CI; a weekly OWASP ZAP baseline scan. [docs/hardening.md](docs/hardening.md)

### Changed
- A call opens the 24-hour reply window like a message, and the reply box, consent panel and AI queue all say so
  ("Replying to their call").
- The AI approval-queue email repeats every 6 hours instead of hourly, or at once if the queue grows by 5.
- Call follow-up drafts greet the caller by name even when the model writes "Hi Customer".
- New security headers: Cross-Origin-Opener-Policy on the site, Cross-Origin-Resource-Policy on the API.

### Numbers
- 409 .NET tests and 11 Playwright end-to-end tests; six database migrations (Day10Bot to Day15AiCost).
- AI evaluation: Gemini 90 / 100 against a rules-only baseline of 75.
- AI cost of a call summary on the live site: about 760 tokens, under $0.001 a call.
- ZAP baseline: no High findings.

### Known limits
- WhatsApp runs on Meta's test number, which is registered on 18 Dec 2026; the two message templates follow.
- The voice receptionist is reached through ElevenLabs' web widget; its phone number comes with the Twilio number.
- Missed-call text-back is shown with the inbox simulator until the Twilio number is bought.

## v1.0.0, 15 Dec 2026: Phase 1, CRM and unified inbox (Days 1–9)

- Gateway with sign-in, MFA, roles and rate limits; CRM and Messaging services; CI with tests, Docker smoke test and
  secret scan; deploy to Render and Vercel.
- Three workspaces, pipelines and stages; five intake sources with de-duplication and round-robin routing; CSV import.
- Hot / warm / cool scores with reasons; consent per channel; one STOP stops every channel; texting hours.
- Unified inbox: email, SMS, WhatsApp, Telegram and a website chat widget, one thread per contact.
- AI labels, summaries and suggested replies that wait for approval; evaluation set (89 / 100).
- Journeys: speed-to-lead, stage-triggered and birthday sequences; dashboard v1.
