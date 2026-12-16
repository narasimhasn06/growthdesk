# Menu bot (Day 10)

A WhatsApp and Telegram menu bot for Falcon Sports Academy (the brief behind Upwork job #10). It answers with
fixed text, not AI: the same choice always gets the same answer.

## What it does

| Customer sends | Bot replies | Thread after |
|---|---|---|
| First message, a greeting, `menu`, `0`, `/start` | Welcome and the menu, in the message's language | Bot: menu |
| `1` / `register` / `تسجيل` | Registration link | Bot: menu |
| `2` / `renew` / `تجديد` | Renewal link | Bot: menu |
| `3` / `prices` / `الأسعار` | The workspace's price list | Bot: menu |
| `4` / `staff` / `موظف` | "I've passed your chat to our team" | Needs a person, bot paused |
| Two replies in a row that aren't a choice | "A person will help" | Needs a person, bot paused |
| `English` / `عربي` | The menu in that language | Bot: menu |

- **Language:** Arabic letters in the message mean Arabic, Latin letters mean English, and a bare number keeps
  the language so far. Arabic-Indic digits (١٢٣٤) count as numbers.
- **Paused:** once the bot hands over, or a person replies on WhatsApp or Telegram, the bot stays quiet. It starts
  again when the thread is closed and the customer writes again, when the customer sends `menu` or `0`, or when
  someone presses **Hand back to bot** in the thread.
- **Consent:** every bot reply goes through the same send check as a person's (Day 5). Replying to someone who
  just wrote is allowed; `STOP` gets no reply and blocks every channel.
- **Speed:** the outbox is woken as soon as a reply is queued, so it leaves within seconds, not at the next
  30-second poll.
- **AI:** a message the bot answered isn't sent to the AI. A handoff is, so the team gets the summary and labels.

Settings (managers): **AI → WhatsApp and Telegram menu bot**: on or off, the two links, and the price list in
English and Arabic. API: `GET`/`PUT /api/crm/w/{ws}/bot`, `POST /api/crm/w/{ws}/inbox/conversations/{id}/bot`
(hand back). Code: `services/crm/GrowthDesk.Crm.Api/Bot/BotScript.cs` (rules, no database) and
`Inbox/InboxService.cs` (`ApplyBotTurnAsync`).

## WhatsApp templates (Day 10 Part B)

Inside the 24-hour window the bot's replies are plain text. Messages that start a conversation (journeys) need
approved templates. These are submitted on Friday once the test number is registered. Category: **Utility**.

| Name | Language | Body |
|---|---|---|
| `gd_speed_to_lead` | en_GB | Hi {{1}}, thanks for contacting {{2}}. Our team will call you shortly. Reply here with a good time to talk. |
| `gd_speed_to_lead` | ar | مرحباً {{1}}، شكراً لتواصلك مع {{2}}. سيتصل بك فريقنا قريباً. أرسل لنا هنا الوقت المناسب للتواصل. |
| `gd_trial_reminder` | en_GB | Hi {{1}}, your trial session at {{2}} is booked. Please bring sports shoes and a water bottle, and arrive 10 minutes early. |
| `gd_trial_reminder` | ar | مرحباً {{1}}، تم حجز حصتك التجريبية في {{2}}. يرجى إحضار حذاء رياضي وزجاجة ماء والحضور قبل الموعد بـ 10 دقائق. |
| `gd_renewal_reminder` | en_GB | Hi {{1}}, the current term at {{2}} ends soon. Reply RENEW and the front desk will help you renew. |
| `gd_renewal_reminder` | ar | مرحباً {{1}}، ينتهي الفصل الحالي في {{2}} قريباً. أرسل "تجديد" وسيساعدك فريق الاستقبال في التجديد. |

Sample values for Meta's review: {{1}} = `Omar`, {{2}} = `Falcon Sports Academy`.
