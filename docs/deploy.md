# Deploying GrowthDesk (Day 9 Part B)

Live site: https://growthdesk.narasimhasn.com (Vercel) · API: https://growthdesk-ubvh.onrender.com (Render)

```
visitor ──► Vercel (web, growthdesk.narasimhasn.com)
              │  /api/* rewrite (vercel.json)
              ▼
            Render free web service "growthdesk", Oregon (growthdesk-ubvh.onrender.com)
              └─ one container (deploy/render): gateway on $PORT ─► CRM :8081, Messaging :8082
                                   │
                                   ▼
            Neon Postgres "growthdesk", AWS US West 2 (Oregon), SSL Mode=VerifyFull
```

## Why it looks like this

- **One container.** Render's free plan gives each service its own small instance that sleeps on its own;
  three services would mean three cold starts. `deploy/render/start.sh` runs all three .NET processes and
  stops the container if any of them exits, so Render restarts it.
- **Oregon for both.** Google's Gemini API refused Render Singapore for ClaimsDesk ("User location is not
  supported"). Neon sits in the same region to keep database calls short. Keep Render in a US region.
- **Email by Brevo's HTTPS API.** Render's free plan blocks SMTP ports. With `Brevo__ApiKey` set, alerts and
  test-recipient email go through Brevo; other email is a dry run (`Smtp__Host` is empty in start.sh).
- **Live sending stays off.** `Channels__LiveSend=false`: SMS, WhatsApp and email reach only
  `Channels__TestRecipients` (your own phone and email). The demo contacts are fictional.
- **n8n stays local.** The "tell the team" journey steps are skipped on the live site (no
  `Journeys__N8nWebhookKey`); intake from n8n is shown in the walkthrough video instead.
- **Proxy:Hops=2.** Vercel then Render's Cloudflare edge. The rate limits key on `X-Vercel-Forwarded-For`
  (see gateway/Auth/ClientAddress.cs).

## Render environment variables (service growthdesk)

| Variable | Value |
|---|---|
| `Proxy__Hops` | `2` |
| `Jwt__SigningKey` | from `deploy/secrets.local.txt` |
| `Internal__Key` | from `deploy/secrets.local.txt` |
| `Seed__DefaultPassword` | from `deploy/secrets.local.txt` (Ava, Ben, Cara, Vera) |
| `Seed__DemoViewerPassword` | from `deploy/secrets.local.txt` (demo@growthdesk.test, read-only) |
| `Seed__DemoData` | `true` |
| `ConnectionStrings__Identity` | Neon string, see below |
| `ConnectionStrings__Crm` | same string |
| `ConnectionStrings__Messaging` | same string |
| `Ai__Provider` | `Gemini` |
| `Ai__GeminiApiKey` | your Gemini key |
| `Brevo__ApiKey` | the growthdesk Brevo API key (`xkeysib-…`) |
| `Smtp__From` | `hello@narasimhasn.com` |
| `Alerts__BaseUrl` | `https://growthdesk.narasimhasn.com` |
| `Journeys__AppBaseUrl` | `https://growthdesk.narasimhasn.com` |
| `Channels__LiveSend` | `false` |
| `Channels__TestRecipients` | your own email and phone, comma-separated, phone as +E.164 |
| `Channels__PublicBaseUrl` | `https://growthdesk-ubvh.onrender.com` |
| `Support__Email` | `narasimha.automation@outlook.com` |

Optional, only once the account is ready: `Twilio__*`, `WhatsApp__*`, `Telegram__*`, `ElevenLabs__*`
(names as in compose.yaml, with `__` for `:`).

Optional (Day 15): `Ai__InputUsdPerMillion` and `Ai__OutputUsdPerMillion` for the AI cost estimate (unset = the
provider's list price for its default model); `RateLimits__HooksPerMinute` (60) and `RateLimits__ChatPerMinute` (90).

Neon connection string (one database, every service uses its own schema):

```
Host=<ep-…>.us-west-2.aws.neon.tech;Database=growthdesk;Username=<owner role>;Password=<password>;SSL Mode=VerifyFull;Timeout=60
```

Use the **direct** host (not `-pooler`): the services run EF Core migrations at start-up.
`Timeout=60` gives Neon time to wake from sleep.

## The agents service (Day 24, Render service growthdesk-agents)

A second free web service from the same repo ([ADR 0007](adr/0007-python-agents-service.md)). Region Oregon, runtime
Docker, **root directory `services/agents`**, Dockerfile path `./Dockerfile`, health check path `/health`, auto-deploy off.

| Variable on growthdesk-agents | Value |
|---|---|
| `JWT_SIGNING_KEY` | the same value as `Jwt__SigningKey` on growthdesk |
| `INTERNAL_KEY` | the same value as `Internal__Key` on growthdesk |
| `CRM_BASE_URL` | `https://growthdesk-ubvh.onrender.com` |
| `AI_PROVIDER` | `Gemini` |
| `GEMINI_API_KEY` | your Gemini key |
| `DATABASE_URL` | Day 25: Neon's own connection string for `growthdesk` (`postgresql://…?sslmode=require`), **direct**, not the pooled host |

| Variable on growthdesk | Value |
|---|---|
| `ReverseProxy__Clusters__agents__Destinations__d1__Address` | the agents service's address, `https://growthdesk-agents….onrender.com/` |

To change the internal key, change it on both services. Both share Render's 750 free instance hours a month, so keep
at most one of them awake.

## Vercel (project growthdesk)

Root directory `web`, framework Vite. Environment variables `VITE_DEMO_EMAIL` and `VITE_DEMO_PASSWORD`
(Production). Domain `growthdesk.narasimhasn.com`. `web/vercel.json` rewrites `/api/*` to the API domain and
sets the security headers. It also passes on the three `/.well-known/oauth-*` addresses where Claude reads how to sign in
([mcp.md](mcp.md)).

## Cloudflare DNS (narasimhasn.com)

| Type | Name | Target | Proxy |
|---|---|---|---|
| CNAME | `growthdesk` | the value Vercel shows (e.g. `cname.vercel-dns.com`) | DNS only (grey) |

Grey cloud, so Vercel can issue its certificate. The API has no custom domain: Render's free Hobby plan allows two
and ServiceDesk and ClaimsDesk use them. Visitors never see the Render address, because Vercel rewrites `/api/*` to it;
only provider webhooks and the chat widget call it directly. To add `api.growthdesk.narasimhasn.com` later (a card on
Render, $0.25 a month), add the domain in Render, a grey CNAME to `growthdesk-ubvh.onrender.com`, and point
`web/vercel.json` and `Channels__PublicBaseUrl` at it.

## Deploys

- **API:** CI's `deploy` job calls the Render deploy hook (`RENDER_DEPLOY_HOOK` secret) after api, web, stack and
  secrets pass on main. Render's auto-deploy is off so a red build never goes live.
- **Agents:** the same job then calls `RENDER_AGENTS_DEPLOY_HOOK`; until that secret exists it skips this step with a notice.
- **Web:** Vercel builds every push to main from its Git connection.
- **Keep-awake:** cron-job.org calls `https://growthdesk-ubvh.onrender.com/health` every 10 minutes.

## Known limits on the live site

Render free cold start (about a minute after sleep), Neon sleep (first call waits), n8n local only, live
sending to test recipients only, WhatsApp on Meta's test number pending registration, fake data only.
