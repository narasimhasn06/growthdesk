# Hardening (Day 15)

What GrowthDesk does to stay up, stay cheap and keep strangers out, and how each part is checked.

## Rate limits (gateway)

Every limit counts per visitor address (Vercel's or Cloudflare's header for the real address on Render) in a
one-minute window. A refused request gets `429 Too Many Requests` with `Retry-After: 60`.

| Route | Who calls it | Limit per minute | Setting |
|---|---|---|---|
| `/api/auth/login`, `/mfa/*` | people signing in | 5 | `RateLimits:LoginPerMinute` |
| `/api/hooks/*` | lead forms, intake webhooks, the voice agent's tools | 60 | `RateLimits:HooksPerMinute` |
| `/api/hooks/{ws}/chat/*` | the website chat widget | 90 | `RateLimits:ChatPerMinute` |
| everything else | the app, partners' webhooks | 120 | `RateLimits:RequestsPerMinute` |

Five wrong passwords also lock the account for 15 minutes (ASP.NET Core Identity), and wrong authenticator codes
count towards the same lockout.

## AI cost per call

The AI client reads the token counts every answer reports (Gemini `usageMetadata`, Claude `usage`; Gemini's thinking
tokens count as output) and logs each request with an estimated cost. Voice-agent calls keep their tokens and cost on the
call (`calls.AiInputTokens`, `AiOutputTokens`, `AiCostUsd`), and the Calls page shows them per call with a total for the
calls listed. The estimate uses list prices per million tokens: `Ai:InputUsdPerMillion` / `Ai:OutputUsdPerMillion`, or
by default each model's own (0.30 / 2.50 USD for `gemini-3.5-flash-lite`, 0.10 / 0.50 USD for `claude-haiku-5-5`; the list is in
`AiCost`). Until Day 27 the Gemini estimate used 0.10 / 0.40 USD, so older amounts are too low. Check
the provider's price page when the model changes; it is an estimate, not the bill.

When the rules write a call summary instead of the AI, the call says why (`calls.AnalysisNote`): AI off, no transcript,
the hourly AI cap, an AI error or timeout, or an answer that wasn't usable JSON.

## Evaluation set

The AI page runs ten known messages through the analyser and scores the answers (Day 8). "Rules only" runs the same
cases through the keyword rules, so the AI's score always has a baseline next to it, without switching AI off.

## End-to-end tests

`web/e2e` holds Playwright tests of the built app against a real, fresh stack: Ava enrols her authenticator once
(setup project), then the tests sign in with codes from that key. They cover sign-in (wrong password, two-step,
redirect when signed out), the inbox, the evaluation set, bookings, calls, pipeline, contacts, the dark theme, the
viewer's read-only reply box and the phone layout. CI runs them in the `stack` job; locally,
`scripts\day15-e2e.ps1` runs them on a throw-away stack and leaves your own stack as it was.

## ZAP baseline scan

`.github/workflows/zap.yml` runs OWASP ZAP's passive baseline scan against the live site and the API every Monday, or
from the Actions tab. It only looks, never attacks. Known, accepted findings are in `.zap/rules.tsv` with the reason.
Locally: `docker run --rm -t ghcr.io/zaproxy/zaproxy:stable zap-baseline.py -t https://growthdesk.narasimhasn.com`.

First run, 17 Dec 2026: no High findings. Fixed: Cross-Origin-Opener-Policy on the site and Cross-Origin-Resource-Policy
on the API. Accepted, with the reason in `.zap/rules.tsv`: `style-src 'unsafe-inline'` (React style attributes; scripts
stay `'self'`), `Access-Control-Allow-Origin: *` on Vercel's public static files, and informational notes. Still a Low
warning: no Cross-Origin-Embedder-Policy on the site, left off because `require-corp` adds risk for no gain here.

## Alert emails

The AI approval-queue email goes when more than 5 drafts wait or the oldest has waited 24 hours, then repeats every
6 hours while that lasts, or at once if 5 more drafts have joined since the last one.
