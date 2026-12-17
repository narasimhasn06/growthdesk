// Day 16: screenshots of the Phase 2 screens on the live site, for the walkthrough video.
// Signs in with the read-only demo button, so nothing can change. Run from the web folder:
//   node scripts/capture-phase2.mjs "D:\ws\Projects\portfolio-build\profile-assets\youtube-videos\growthdesk-phase2-video\shots"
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

await page.goto(SITE + '/login')
await page.getByRole('button', { name: 'Try the demo (read-only)' }).click()
await page.getByRole('heading', { name: /^Welcome/ }).waitFor()
await workspace('Harbourline Estates')

await step('home', async () => { await go('Home'); await snap('home.jpg') })
await step('calls', async () => { await go('Calls'); await page.getByText('Recent calls').waitFor(); await snap('calls.jpg') })
await step('bookings', async () => { await go('Bookings'); await snap('bookings.jpg') })
await step('ai', async () => { await go('AI'); await page.getByText('Approval queue').waitFor(); await snap('ai.jpg') })
await step('texter thread', async () => { await thread('Nina Brooks'); await snap('inbox-texter.jpg', false) })
await step('missed-call thread', async () => { await thread('Priya Caller'); await snap('inbox-missed.jpg', false) })
await step('voice thread', async () => { await thread('Sam Caller'); await snap('inbox-voice.jpg', false) })
await step('falcon bot', async () => {
  await workspace('Falcon Sports Academy')
  await thread(null, 'WhatsApp')
  await snap('falcon-whatsapp.jpg', false)
})
await step('falcon telegram', async () => { await thread(null, 'Telegram'); await snap('falcon-telegram.jpg', false) })

await browser.close()
console.log('done:', out)
