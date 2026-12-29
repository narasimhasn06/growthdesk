// Day 32: fills the empty Zoho Books TEST organisation with made-up customers, invoices, payments and expenses around last
// week, so the finance report has something to say. Run from the repo root:  node scripts/zoho-sample.mjs
// The code it asks for may create records; its key is used now and not saved. No email goes to anybody.
import { ask, call, envValue, exchange, settings, stop } from './zoho-lib.mjs'

const s = settings()
const org = envValue('ZOHO_ORGANIZATION_ID')
if (!org) stop('Run zoho-connect.mjs first.')
const need = ['settings.READ', 'accountants.READ', 'contacts.CREATE', 'contacts.READ', 'invoices.CREATE', 'invoices.READ', 'customerpayments.CREATE', 'expenses.CREATE']
console.log(`
On https://api-console.zoho.${s.domain}, Self Client, "Generate Code", with this scope (10 minutes):

   ${need.map(n => `ZohoBooks.${n}`).join(',')}
`)
const code = await ask('Paste the code here and press Enter: ')
if (!code) stop('No code was pasted.')
const { access_token: token } = await exchange(s, code)
const zoho = (method, path, body, query) => call(s, token, method, path, body, { organization_id: org, ...query })

try {
  const me = (await zoho('GET', 'organizations')).organizations.find(o => String(o.organization_id) === org)
  if (!me) stop('This code belongs to another account than the saved organisation.')
  const existing = await zoho('GET', 'invoices')
  if (existing.invoices.length > 0) stop(`"${me.name}" already has invoices, so nothing was added. This script is for an empty test organisation.`)
  if ((await ask(`Add made-up records to "${me.name}" (${me.currency_code})? Type yes: `)).toLowerCase() !== 'yes') stop('Nothing was added.')

  // days relative to last week's Monday
  const today = new Date()
  const monday = new Date(Date.UTC(today.getFullYear(), today.getMonth(), today.getDate() - ((today.getDay() + 6) % 7) - 7))
  const day = n => new Date(monday.getTime() + n * 86_400_000).toISOString().slice(0, 10)

  const accounts = (await zoho('GET', 'chartofaccounts', null, { filter_by: 'AccountType.Active' })).chartofaccounts
  const find = (type, ...names) => names.map(n => accounts.find(a => a.account_type === type && a.account_name.toLowerCase().includes(n))).find(Boolean) ?? accounts.find(a => a.account_type === type)
  const cash = find('cash', 'petty') ?? find('bank', '')
  const expense = (...names) => find('expense', ...names)
  if (!cash || !expense('')) stop('The organisation has no cash or expense account yet. Open Zoho Books once, finish its setup, and try again.')

  const customers = {}
  for (const name of ['Omar Haddad', 'Nina Brooks', 'Priya Shah', 'Marina View Lettings']) {
    customers[name] = (await zoho('POST', 'contacts', { contact_name: `${name} (sample)`, contact_type: 'customer' })).contact.contact_id
  }
  const invoice = async (customer, what, amount, from, due, paidOn, paid) => {
    const made = (await zoho('POST', 'invoices', {
      customer_id: customers[customer], date: day(from), due_date: day(due), line_items: [{ name: what, rate: amount, quantity: 1 }],
    })).invoice
    await zoho('POST', `invoices/${made.invoice_id}/status/sent`)   // marked as sent; nothing is emailed
    if (paidOn !== undefined) {
      await zoho('POST', 'customerpayments', {
        customer_id: customers[customer], payment_mode: 'banktransfer', amount: paid ?? made.total, date: day(paidOn),
        invoices: [{ invoice_id: made.invoice_id, amount_applied: paid ?? made.total }],
      })
    }
    console.log(`  ${made.invoice_number}: ${what}, ${made.total}`)
  }
  await invoice('Priya Shah', 'Letting fee', 900, -45, -15, -20, 650)     // partly paid, long overdue
  await invoice('Nina Brooks', 'Valuation report', 450, -6, 2)            // overdue
  await invoice('Omar Haddad', 'Management fee, November', 380, -5, 9, -3)   // the week before, paid
  await invoice('Omar Haddad', 'Sale commission, first part', 1200, 0, 14)
  await invoice('Marina View Lettings', 'Tenant search', 640, 2, 9)
  await invoice('Nina Brooks', 'Photography', 180, 3, 10, 4)              // last week, paid
  await invoice('Marina View Lettings', 'Inventory check', 220, 1, 8, 5)

  for (const [names, amount, on] of [[['advertising'], 240, 1], [['rent'], 850, 2], [['travel', 'automobile'], 46.5, 4], [['office'], 72.25, -4]]) {
    const account = expense(...names)
    await zoho('POST', 'expenses', { account_id: account.account_id, paid_through_account_id: cash.account_id, date: day(on), amount })
    console.log(`  Expense: ${account.account_name}, ${amount}`)
  }
  console.log(`\nDone. Last week in the books: 4 invoices, 2 payments and 3 expenses.`)
} catch (e) {
  stop(`${e.message}\nWhat was made before this stays in Zoho Books. Paste this line into the chat (it holds no key).`)
}
