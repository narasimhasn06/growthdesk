# ADR 0004: AI on messages, with every reply approved by a person

Date: 15 Dec 2026. Status: accepted (Day 8).

## Context
The Upwork posts GrowthDesk answers ask for AI that triages and answers customer messages across channels. An AI reply
that goes out on its own can promise a price, a date or a refund the business never agreed to, answer a complaint
badly, or leak personal data. The businesses also want a measure of how good the AI is before trusting it.

## Decision
1. One model call per inbound customer message returns labels, a thread summary and a suggested reply as JSON, through
   Microsoft.Extensions.AI's `IChatClient` (ADR 0001, decision 7). Gemini is the default; Claude is a setting.
2. Every suggested reply waits in an approval queue. A person approves it, edits and sends it, or rejects it. Approval
   sends it through the normal reply path, so consent and texting hours still apply. There is no auto-send setting.
3. Personal data is masked before text leaves: emails, links, long numbers and the contact's names.
4. Fixed rules override the model: complaints, anger, legal, safety and payment disputes always go to a person, and a
   reply with contact details, links, numbers or prices is never offered.
5. When AI is off, over its hourly cap or failing, keyword rules label messages; nothing else changes.
6. A fixed evaluation set with a score is kept in the code and can be run from the AI page.

## Consequences
- The team stays in charge of every word sent; the AI saves typing, not judgement.
- Drafts can go stale; they are marked Superseded when the thread moves on, and the Messaging service emails an alert
  when the queue backs up.
- Masking names means the model sees "[customer]"; drafts read naturally because the first name is put back.
- The rules fallback means the inbox still sorts and flags without a key, at lower accuracy (the evaluation shows by how much).

## Alternatives considered
- Auto-send for "safe" categories: rejected for now; the evaluation set is the evidence needed before revisiting it.
- A separate call each for labels, summary and reply: three times the cost and latency for little gain.
- The provider SDKs (Google.GenAI, Anthropic): more packages to keep current; plain HTTP behind `IChatClient` is enough.
