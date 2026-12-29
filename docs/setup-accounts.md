# Outside accounts and where their settings live

GrowthDesk talks to these services. No real value is ever committed: names are in `.env.example`,
values go into user-secrets (when you `dotnet run` the Messaging API), the git-ignored `.env`
(Docker stack) and Render environment variables (production).

| Service | Account / sandbox | Settings | Status (14 Dec 2026) |
| --- | --- | --- | --- |
| Twilio | GrowthDesk subaccount under the existing account | `Twilio:AccountSid`, `Twilio:ApiKeySid`, `Twilio:ApiKeySecret`, `Twilio:FromNumber` | Subaccount and API key made; number bought on Day 10 |
| Brevo | narasimhasn.com authenticated (DKIM, DMARC); sender `GrowthDesk <hello@narasimhasn.com>` | `Brevo:ApiKey` | Test email delivered |
| Meta WhatsApp Cloud API | App "GrowthDesk Demo", Meta test number | `WhatsApp:AppId`, `WhatsApp:AppSecret`, `WhatsApp:BusinessAccountId`, `WhatsApp:PhoneNumberId`, `WhatsApp:AccessToken`, `WhatsApp:VerifyToken` | IDs saved; test number registration rate-limited, retry later. Permanent token on Day 5 |
| Telegram | Bot "GrowthDesk Alerts" | `Telegram:BotToken`, `Telegram:AlertChatId` | Pending (new number locked by Telegram for a day) |
| Shopify | Dev store `northpaw-treats-demo.myshopify.com` (Basic plan features, test data) | `SHOPIFY_*` in `.env.example` | Store made; Admin API app in Phase 3 |
| ElevenLabs Agents | Agent "Harbourline Receptionist", guardrails on; restricted key `growthdesk` (Agents write, Voices read, 5,000-credit cap) | `ElevenLabs:ApiKey`, `ElevenLabs:HarbourlineAgentId` | Agent tested in the browser |
| Zoho Books | Test organisation; Self Client on api-console.zoho.in, reading only (`node scripts/zoho-connect.mjs`) | `ZOHO_*` in `.env.example`; `Zoho__*` on Render | Day 32 |
| Asana | Personal access token and one project | `ASANA_*` in `.env.example`; `Asana__*` on Render | Day 32 |

## Setting the values locally

From the repo root, once per value (PowerShell asks for each one so it stays out of your history):

```powershell
$p = "services/messaging/GrowthDesk.Messaging.Api"
foreach ($k in "Twilio:AccountSid","Twilio:ApiKeySid","Twilio:ApiKeySecret","Brevo:ApiKey",
               "WhatsApp:AppId","WhatsApp:AppSecret","WhatsApp:BusinessAccountId","WhatsApp:PhoneNumberId",
               "ElevenLabs:ApiKey","ElevenLabs:HarbourlineAgentId") {
  $v = Read-Host "$k (Enter to skip)"
  if ($v) { dotnet user-secrets set $k $v --project $p | Out-Null }
}
dotnet user-secrets list --project $p   # check names only; values print here, so don't screenshot it
```

For the Docker stack, put the same values into `.env` under the matching `UPPER_CASE` names.
