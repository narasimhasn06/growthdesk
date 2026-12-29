# ADR 0016: Content is written by the AI, approved and posted by people

Date: 29 Dec 2026 (Day 33). Status: accepted.

## Context

Three of the job posts ask for content agents: a calendar, captions and video scripts. A post is public. A wrong price or an invented review
can't be taken back quietly.

## Decision

1. **No posting.** A person copies the approved text and marks it as posted. An API client for a channel can follow when a client has accounts.
2. **One list of facts per workspace** is the only proof. Rules and the checker hold back what isn't in it.
3. **Rules first, then the second model.** Rules are free and always the same, and the checker sees only what passed. A reason
   from either gets the AI one second try, because it often repairs the text; after that a person decides.
4. **Its own checker prompt.** The one from Day 27 is about answers to customers and would call a general tip an invented fact. It is measured (ADR 0012), so
   it stays as it is.
5. **Planned rows first, written afterwards** by a worker, as for voice notes (ADR 0015). A unique index on workspace, day and slot stops double posts.
6. **An edit cancels the approval.** What was approved is what goes out.
7. **In the CRM service.** It needs the workspace, its roles, the products and the checker, which are there already.

## Consequences

- With AI off the calendar still works as a plan, with empty drafts.
- The facts have to be kept up to date by hand; the knowledge base (ADR 0008) holds the longer documents.
- The new prompts have no evaluation score yet.

## Alternatives considered

| Option | Why not |
| --- | --- |
| Posting through the channels' APIs | Needs business accounts and app reviews that three invented businesses can't have |
| Facts from the knowledge base | It answers a question; a post has none. It also holds what is for the team only, such as commissions |
| One AI call for the whole week | Cheaper, but one bad answer loses the week, and one held post can't be written again alone |
| Template posts when AI is off | Filler that someone might approve |
