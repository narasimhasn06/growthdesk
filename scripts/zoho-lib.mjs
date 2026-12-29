// Day 32: shared by zoho-connect.mjs and zoho-sample.mjs. Needs Node 20 or later, no packages.
import { readFileSync, writeFileSync } from 'node:fs'
import { createInterface } from 'node:readline/promises'
import { fileURLToPath } from 'node:url'

const envFile = process.env.GROWTHDESK_ENV ?? fileURLToPath(new URL('../.env', import.meta.url))

export function stop(text) { console.error(`\nSTOPPED: ${text}`); process.exit(1) }

/** The last line with this name wins, as in Docker Compose. */
export function envValue(name) {
  const line = readFileSync(envFile, 'utf8').split(/\r?\n/).filter(l => l.startsWith(`${name}=`)).at(-1)
  return line ? line.slice(name.length + 1).trim().replace(/^"(.*)"$/, '$1') : ''
}

/** Replaces the last line with this name, or adds one. Every other line stays as it is. */
export function saveEnv(name, value) {
  const text = readFileSync(envFile, 'utf8')
  const nl = text.includes('\r\n') ? '\r\n' : '\n'
  const lines = text.split(/\r?\n/)
  const at = lines.findLastIndex(l => l.startsWith(`${name}=`))
  if (at >= 0) lines[at] = `${name}=${value}`
  else {
    while (lines.at(-1) === '') lines.pop()
    lines.push(`${name}=${value}`, '')
  }
  writeFileSync(envFile, lines.join(nl))
}

export async function ask(question) {
  const rl = createInterface({ input: process.stdin, output: process.stdout })
  try { return (await rl.question(question)).trim() } finally { rl.close() }
}

export function settings() {
  const [id, secret, domain] = [envValue('ZOHO_CLIENT_ID'), envValue('ZOHO_CLIENT_SECRET'), envValue('ZOHO_DOMAIN') || 'in']
  if (!id || !secret) stop('Put ZOHO_CLIENT_ID and ZOHO_CLIENT_SECRET in .env first (api-console.zoho.in, Self Client, Client Secret).')
  if (!['com', 'eu', 'in', 'com.au', 'jp', 'sa', 'uk'].includes(domain)) stop(`ZOHO_DOMAIN can't be ${domain}.`)
  return {
    id, secret, domain,
    accounts: process.env.ZOHO_TEST_BASE ?? `https://accounts.zoho.${domain}`, api: process.env.ZOHO_TEST_BASE ?? `https://www.zohoapis.${domain}`,
  }
}

/** The one-time code from the Self Client page for tokens. */
export async function exchange(s, code) {
  const res = await fetch(`${s.accounts}/oauth/v2/token`, {
    method: 'POST', body: new URLSearchParams({ grant_type: 'authorization_code', client_id: s.id, client_secret: s.secret, code }),
  })
  const body = await res.json().catch(() => ({}))
  if (!body.access_token) {
    stop({
      invalid_code: 'Zoho says the code is wrong, used or too old. Make a new one and paste it within its time.',
      invalid_client: "Zoho didn't accept the client id: check ZOHO_CLIENT_ID, and that the account is on zoho." + s.domain + ' (else set ZOHO_DOMAIN).',
      invalid_client_secret: "Zoho didn't accept the client secret: check ZOHO_CLIENT_SECRET.",
    }[body.error] ?? `Zoho gave no token (${res.status} ${body.error ?? ''}).`)
  }
  return body
}

export async function call(s, token, method, path, body, query = {}) {
  const res = await fetch(`${s.api}/books/v3/${path}?${new URLSearchParams(query)}`, {
    method, headers: { Authorization: `Zoho-oauthtoken ${token}`, ...(body ? { 'content-type': 'application/json' } : {}) }, body: body ? JSON.stringify(body) : undefined,
  })
  const json = await res.json().catch(() => ({}))
  if (!res.ok || (json.code ?? 0) !== 0) throw new Error(`${method} ${path}: ${res.status} ${json.message ?? ''}`)
  return json
}
