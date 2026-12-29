// Checks the GrowthDesk bot and points Telegram at the live site again, as after a new bot token. Run from the repo root:
//   node scripts/telegram-webhook.mjs
// Reads TELEGRAM_BOT_TOKEN and TELEGRAM_WEBHOOK_SECRET from .env and prints neither.
import { ask, envValue, stop } from './zoho-lib.mjs'

const site = (process.argv[2] ?? 'https://growthdesk-ubvh.onrender.com').replace(/\/$/, '')
const hook = `${site}/api/channels/hooks/telegram`
const token = envValue('TELEGRAM_BOT_TOKEN')
const secret = envValue('TELEGRAM_WEBHOOK_SECRET')
if (!token || !secret) stop('TELEGRAM_BOT_TOKEN or TELEGRAM_WEBHOOK_SECRET is empty in .env.')

async function bot(method, body = {}) {
  let res
  try {
    res = await fetch(`${process.env.TELEGRAM_TEST_BASE ?? 'https://api.telegram.org'}/bot${token}/${method}`, {
      method: 'POST', headers: { 'content-type': 'application/json' }, body: JSON.stringify(body),
    })
  } catch { stop('Telegram could not be reached.') }   // the error would hold the address, and that holds the token
  const json = await res.json().catch(() => ({}))
  if (!json.ok) stop(res.status === 401 || res.status === 404 ? 'Telegram does not accept the token in .env. Copy it again from BotFather.' : `Telegram: ${json.description ?? res.status}`)
  return json.result
}

async function show() {
  const w = await bot('getWebhookInfo')
  console.log(`   Webhook: ${w.url || 'none'}\n   Messages waiting: ${w.pending_update_count ?? 0}`)
  if (w.last_error_message) console.log(`   Last error, ${new Date(w.last_error_date * 1000).toLocaleString()}: ${w.last_error_message}`)
  return w
}

const me = await bot('getMe')
console.log(`1. The token in .env is good: @${me.username}`)

console.log('2. Asking the live site (up to a minute if it was asleep)...')
let status
try {
  const res = await fetch(hook, {
    method: 'POST', headers: { 'content-type': 'application/json', 'X-Telegram-Bot-Api-Secret-Token': secret }, body: '{}', signal: AbortSignal.timeout(90_000),
  })
  status = res.status
} catch { stop(`${site} did not answer. Wait for Render to finish its deploy and run this again.`) }
if (status === 401) stop('The live site has another secret: make Telegram__WebhookSecret on Render the same as TELEGRAM_WEBHOOK_SECRET in .env, wait for the deploy, and run this again.')
if (status !== 200) stop(`The live site answered ${status}. Wait for Render to finish its deploy and run this again.`)
console.log('   It answers, and its secret is the one in .env.')

console.log('3. What Telegram has now:')
await show()
if ((await ask(`\nPoint Telegram at ${hook}? Type yes: `)).toLowerCase() !== 'yes') stop('Nothing was changed.')
await bot('setWebhook', { url: hook, secret_token: secret })
await new Promise(r => setTimeout(r, 5000))
console.log('4. Set. Telegram has now:')
await show()
