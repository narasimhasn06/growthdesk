// Day 23: screenshots of the Phase 3 screens on the live site, for the walkthrough video.
// Signs in with the read-only demo button, so nothing can change. Run from the web folder:
//   node scripts/capture-phase3.mjs "D:\ws\Projects\portfolio-build\profile-assets\youtube-videos\growthdesk-phase3-video\shots"
import { chromium } from '@playwright/test'
import { mkdirSync } from 'node:fs'
import { join } from 'node:path'

const SITE = process.env.SITE ?? 'https://growthdesk.narasimhasn.com'
const out = process.argv[2] ?? 'shots'
mkdirSync(out, { recursive: true })

const browser = await chromium.launch()
const page = await browser.newPage({ viewport: { width: 1464, height: 823 }, colorScheme: 'light' })
page.setDefaultTimeout(90_000)   // the free Render API can take up to a minute to wake

async function snap(name, full = true) {
  await page.waitForLoadState('networkidle').catch(() => {})
  await page.waitForTimeout(1500)
  await page.screenshot({ path: join(out, name), fullPage: full, type: 'jpeg', quality: 90 })
  console.log('saved', name)
}

async function workspace(name) {
  await page.getByRole('banner').getByLabel('Workspace').selectOption({ label: name })
  await page.waitForTimeout(1000)
}

async function go(label) {
  await page.locator('aside').getByRole('link', { name: new RegExp('^' + label) }).click()
  await page.waitForTimeout(800)
}

async function thread(search, channel) {
  await go('Inbox')
  const list = page.getByRole('region', { name: 'Conversations', exact: true })
  if (channel) await list.getByLabel('Channel').selectOption(channel)
  if (search) await list.getByLabel('Search conversations').fill(search)
  await page.waitForTimeout(1500)
  await list.getByRole('listitem').first().getByRole('button').click()
  await page.waitForTimeout(1500)
}

async function step(name, fn) {
  try { await fn() } catch (e) { console.log('SKIPPED', name, '-', e.message.split('\n')[0]) }
}

async function tab(name) {
  await page.getByRole('tab', { name: new RegExp('^' + name) }).click()
  await page.waitForTimeout(1500)
}

await page.goto(SITE + '/login')
await page.getByRole('button', { name: 'Try the demo (read-only)' }).click()
await page.getByRole('heading', { name: /^Welcome/ }).waitFor()

await workspace('Northpaw Treats')
await step('commerce orders', async () => { await go('Commerce'); await tab('Orders'); await snap('commerce-orders.jpg') })
await step('commerce products', async () => { await tab('Products'); await snap('commerce-products.jpg') })
await step('commerce lots', async () => {
  await tab('Lots')
  await snap('commerce-lots.jpg')
  await page.locator('tbody button[aria-expanded]').first().click()
  await page.waitForTimeout(2000)
  await snap('commerce-lot-trace.jpg')
})
await step('commerce wholesale', async () => { await tab('Wholesale'); await snap('commerce-wholesale.jpg') })
await step('commerce reps', async () => { await tab('Reps'); await snap('commerce-reps.jpg') })
await step('commerce suggestions', async () => { await tab('Suggestions'); await snap('commerce-suggestions.jpg') })
await step('commerce log', async () => { await tab('Webhook log'); await snap('commerce-log.jpg') })

for (const [name, slug] of [['Northpaw Treats', 'northpaw'], ['Harbourline Estates', 'harbourline'], ['Falcon Sports Academy', 'falcon']]) {
  await step('payments ' + slug, async () => {
    await workspace(name)
    await go('Payments')
    await tab('Payments')
    await snap(`payments-${slug}.jpg`)
    await tab('Access')
    await snap(`payments-access-${slug}.jpg`)
  })
}

await workspace('Harbourline Estates')
await step('automations', async () => { await go('Automations'); await snap('automations.jpg') })
await step('journeys', async () => { await go('Journeys'); await snap('journeys.jpg', false) })

await browser.close()
console.log('done:', out)
