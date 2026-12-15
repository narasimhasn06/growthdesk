# Journeys (Day 9)

A journey is a short sequence of timed steps started by an event. Managers edit them on the Journeys page; everyone can
read them. See ADR 0005 for why they run in the CRM.

## Triggers

| Trigger | Starts when | Example |
|---|---|---|
| LeadCreated | A new lead arrives in any (or one) pipeline, except CSV imports | Speed-to-lead |
| StageEntered | A lead moves into a stage | Pre-valuation, Post-valuation, Review request |
| Birthday | It is a contact's birthday in the workspace's time zone (optional tag) | Past-client birthday |

## Steps

Each step waits (0 minutes to 60 days after the step before), then either sends a message (Best, Email, SMS or WhatsApp)
or tells the team through n8n. Best means WhatsApp with WhatsApp consent, else SMS with SMS consent, else email.

Placeholders: `{first_name}`, `{last_name}`, `{workspace}`, `{owner}`, `{lead_title}`, `{stage}`, `{review_link}`.

## Stop rules

A journey stops for a contact when they reply (if Stop on reply is on), opt out, the lead moves to another stage (if
Stop on stage change is on), or the journey is switched off. The contact page shows each journey and why it ended.

## WhatsApp templates

Outside the 24-hour window WhatsApp only accepts an approved template. A step can name one (for example
`gd_speed_to_lead`, language `en_GB`, values `first_name,workspace`, matching `{{1}}` and `{{2}}` in WhatsApp
Manager). The template is created and approved in WhatsApp Manager; submitting templates through the API comes on Day 10.

## Seeded journeys

| Workspace | Journeys |
|---|---|
| Harbourline | Speed-to-lead, Pre-valuation, Post-valuation, Review request, Past-client birthday |
| Northpaw | Speed-to-lead, Samples follow-up |
| Falcon | Speed-to-lead (Arabic and English), Trial session reminder, Renewal reminder |

## Dashboard v1

The home page shows the chosen workspace over 7, 30 or 90 days: new leads by source and day, open leads by band,
won/lost and win rate, speed to lead (median time to the first message, share within 5 minutes, share sent
automatically), open leads per stage with their value, inbox load and journey activity.
