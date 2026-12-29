# Content calendar

Posts and short videos for a week, planned from a rhythm, written by the AI, approved by a person. GrowthDesk posts nothing itself.
Why it is built this way: [ADR 0016](adr/0016-content-is-approved-and-posted-by-people.md).

```
weekly rhythm ─▶ Plan this week ─▶ a waiting post per slot ─▶ AI writes ─▶ fixed rules ─▶ checker ─▶ DRAFT ─▶ approve ─▶ copy ─▶ posted
                                                                 ▲              │ once more      │
                                                                 └──────────────┘                └─▶ HELD, with the reason: edit it or have it written again
```

## 1. What a manager sets

- **Weekly rhythm:** up to 14 slots, each with a day, an hour, a channel (Instagram, Facebook, LinkedIn, YouTube, TikTok), post or video,
  English or Arabic, and a theme. YouTube and TikTok take videos only. A planned week keeps what its slots said.
- **What the AI may say:** the facts about the business, up to 4,000 characters. Names of active products in the store are added.

The demo facts repeat the documents in `services/agents/app/samples`. They are a copy: change both when a fact changes.

## 2. The states of a post

| State | Means | A manager can |
| --- | --- | --- |
| Being written | The worker hasn't finished it | skip |
| To check | A draft that passed the checks | approve, edit, have it written again, skip |
| Held | A draft with a problem | edit, have it written again, skip |
| Not written | AI is off, busy or over its cap | write it, have it written again, skip |
| Approved | Ready to copy | mark as posted, edit (then it is a draft again), skip, back to draft |
| Posted | A person said so | take that back |
| Skipped | Not used; its slot isn't planned again that week | back to draft |

Two people can't overwrite each other: every change names the version it was made from, and an old one is refused.

## 3. What is checked

**Fixed rules** (`ContentRules.Problem`): the language, the length for the channel, links and @ names, gaps such as `[name]`, words that promise
(“guaranteed”), a figure that isn't in the facts, and a script that can't be said in its time. Whole numbers up to 10 are allowed (“3 things to
check”) unless they are money or a percentage. If a rule or the checker objects, the AI gets the reason and
one more try, and the new text goes through both again.

**The checker** (Day 27's second model, with a prompt for posts): claims about the business that the facts don't have, invented customers,
pressure, advice, who is welcome, dangerous tips. The second model gets 30 seconds here instead of 10, because
nobody is waiting. If it still doesn't answer, the writer's own
model checks instead (as in [checker.md](checker.md)) and the page says that this is weaker. If neither can, the draft says that it wasn't checked.

A person's own words are only checked for length and shape. Whoever edits a held draft has read it, so editing lets it go.

| Channel | Longest caption (ours) |
| --- | --- |
| LinkedIn | 1,300 characters |
| Instagram, Facebook | 900 |
| YouTube, TikTok | 500 |

A script has 2 to 8 scenes and 12 to 60 seconds. A scene from the AI with too many words for its time gets the seconds it needs.

## 4. What the AI gets, and what it costs

The business's name and trade, the first sentence of the house style (the rest is about replies), the facts, product names, the slot, the date and the last 12 topics. No customer data.
Two to five calls for each post (six or more when the second model is too slow), under the hourly cap that all AI calls on messages share (`Ai:MaxMessageCallsPerHour`, 200). Each post
shows the writer's cost; the checker's isn't in it.

## 5. Who may do what

| | Manager | Seat | Viewer | Claude (MCP) |
| --- | --- | --- | --- | --- |
| Read the calendar, the rhythm and the facts | yes | yes | yes | not a tool yet |
| Plan, edit, approve, skip, settings | yes | no | no | no |

## Endpoints and files

| Endpoint | Who |
| --- | --- |
| `GET /api/crm/w/{ws}/content?week=2027-01-04` | members |
| `POST …/content/plan`, `PUT …/content/settings` | managers |
| `PUT …/content/posts/{id}`, `POST …/content/posts/{id}/approve`, `posted`, `skip`, `reopen`, `rewrite` | managers |

`Content/ContentRules.cs` (no database), `ContentWriter.cs` (prompts, tries, checker), `ContentService.cs` (planning, states), `ContentWorker.cs`
(when poked, and every `Content:PollSeconds`, 60; 0 = off), `ContentSeeder.cs` (demo facts and slots).

## Good to know

- The worker writes one post after another, so that each knows the topics before it. A write cut off by a restart is taken again after 5 minutes.
- These prompts are not in the evaluation set of Day 29.
