# AI texter (Day 11)

The AI texter qualifies new Harbourline Estates leads by text. When a lead from a web form, quiz, Zillow, Meta lead
ad or the API replies by SMS, WhatsApp or Telegram, it asks three questions, one at a time, and saves the answers on
the lead: **when** they want to move, their **budget**, and the **area**.

## How it works

1. A new lead arrives. The speed-to-lead journey (Day 9) texts them within a minute and invites a reply.
2. They reply. The texter reads the reply and sends the next unanswered question:
   "Question 2 of 3: Roughly what budget or price range do you have in mind?"
3. With all three answers, it thanks them, marks the lead **Qualified**, adds the answers to the lead's notes and
   alerts the team.

**Questions the form already answered are skipped.** On its first turn the texter reads the lead's title and notes
("Timeline: 0-3 months" from a quiz, "when are you looking to sell: Within 6 months" from a Meta lead ad, a budget or a
full postcode) and says so: "From your enquiry I have when: 0-3 months, so I'll skip that. Question 2 of 3: …".
Only answers come from the form, never the handoff rules; a reply that says something different wins.

**The AI only reads.** The model (Gemini by default) gets the reply, with names, emails, links and phone numbers
masked. It returns the answers it found, plus flags for the handoff rules. It never writes what the lead receives:
every text is one of the fixed sentences in `Texter/TexterRules.cs` with the workspace's own questions. So the texts
go out without approval, can't invent a price or a promise, and can't be steered by instructions hidden in a reply.
When AI is off, over its hourly cap or failing, patterns read the replies instead (`TexterExtract`).

## When a person takes over

| Rule | Example |
| --- | --- |
| A legal or safety matter | "I'll be contacting my solicitor" |
| An upset or angry reply | "I'm not happy with how this was handled" |
| Asks for a person | "Can someone call me?" |
| Asks about our prices or fees | "How much is your commission?" |
| Two replies in a row that answer nothing | "hmm", then "??" |
| A team member replies in the thread | |

Each rule hands over in the same way:

- The lead is told a team member will reply.
- The thread is flagged **Needs a person** and shows **Bot paused**.
- The lead is marked **Handed to a person**, with the reason.
- The team gets an alert.
- The AI labels the thread as usual.

**Hand back to bot** in the thread starts the texter again from the next reply, keeping the answers it already has.
These leads are never texted: leads typed in by the team, leads imported from a CSV, leads older than 30 days, and
leads in a workspace where the menu bot answers WhatsApp and Telegram (there the texter only uses SMS).

## Team alerts

Alerts go through the Messaging service, which holds the keys:

- **Telegram:** `TELEGRAM_ALERT_CHAT_ID`, your own chat id (a number). The GrowthDesk bot posts there once you have
  started it.
- **Slack:** `TEAM_ALERTS_SLACK_WEBHOOK_URL`, an incoming webhook.

An alert carries the lead's first name, the three answers and a link to the lead. Each alert is logged in the
notification history (kind "Team").

## Where to see it

- **AI page:** the "AI texter for new leads" card holds the on/off switch, the three questions and last week's numbers.
  Questions go out word for word, so they can't contain a link, email, phone number or price.
- **Lead page:** the "AI texter" card shows the status, the answers and the reason for a handoff.
- **Dashboard:**
  - "New leads waiting for a first message", with a live timer (green under 5 minutes, amber under an hour).
  - The texter's numbers.
- **Inbox (managers):** "Simulate a customer message" files a made-up SMS, WhatsApp, Telegram or email message, so you
  can try the texter and the menu bot without a live number. Replies to made-up numbers are dry runs.

API: `GET`/`PUT /api/crm/w/{ws}/texter`, `GET /api/crm/w/{ws}/leads/{id}/qualify`; Messaging `POST /internal/alerts/team`.
