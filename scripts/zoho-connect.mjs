// Day 32: connects GrowthDesk to Zoho Books, for reading only. Run from the repo root:  node scripts/zoho-connect.mjs
// It turns the one-time code of Zoho's Self Client into a lasting key and saves it in .env. No key is printed.
import { ask, call, envValue, exchange, saveEnv, settings, stop } from './zoho-lib.mjs'

const scopes = ['settings', 'invoices', 'customerpayments', 'expenses'].map(m => `ZohoBooks.${m}.READ`).join(',')
const s = settings()

console.log(`
1. Open https://api-console.zoho.${s.domain} and your Self Client, tab "Generate Code".
2. Scope, exactly this line:

   ${scopes}

3. Time duration: 10 minutes. Scope description: GrowthDesk reads the books. Press Create and choose the
   test organisation if it asks.
`)
const code = await ask('Paste the code here and press Enter: ')
if (!code) stop('No code was pasted.')
const token = await exchange(s, code)
if (!token.refresh_token) stop('Zoho gave no lasting key. Make a new code on the Self Client page and try again.')

let orgs
try { orgs = (await call(s, token.access_token, 'GET', 'organizations')).organizations ?? [] }
catch (e) { stop(`${e.message}. Check the scope line, and that Zoho Books is set up.`) }
if (orgs.length === 0) stop('This account has no Zoho Books organisation yet. Make one first.')
orgs.forEach((o, i) => console.log(`  ${i + 1}. ${o.name} (${o.currency_code})`))
let org = orgs.find(o => String(o.organization_id) === envValue('ZOHO_ORGANIZATION_ID')) ?? orgs[0]
if (orgs.length > 1) {
  org = orgs[Number(await ask('Which one is the test organisation? Number: ')) - 1]
  if (!org) stop('That is not one of the numbers. Nothing was saved.')
}
saveEnv('ZOHO_REFRESH_TOKEN', token.refresh_token)
saveEnv('ZOHO_ORGANIZATION_ID', org.organization_id)
saveEnv('ZOHO_DOMAIN', s.domain)
console.log(`\nConnected: GrowthDesk may read "${org.name}" (${org.currency_code}). The key is in .env.`)
