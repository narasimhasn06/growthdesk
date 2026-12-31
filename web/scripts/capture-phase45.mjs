// Day 38: screenshots of the Phase 4 and 5 screens on the live site, for the walkthrough video.
// Signs in with the read-only demo button, so nothing can change. Run from the web folder:
//   node scripts/capture-phase45.mjs "D:\ws\Projects\portfolio-build\profile-assets\youtube-videos\growthdesk-phase45-video\shots"
import { chromium } from '@playwright/test'
import { mkdirSync } from 'node:fs'
import { join } from 'node:path'

const SITE = process.env.SITE ?? 'https://growthdesk.narasimhasn.com'
const out = process.argv[2] ?? 'shots'
mkdirSync(out, { recursive: true })

const browser = await chromium.launch()
const page = await browser.newPage({ viewport: { width: 1464, height: 823 }, deviceScaleFactor: 2, colorScheme: 'light' })
page.setDefaultTimeout(90_000)   // the free Render services can take up to a minute to wake
let skipped = 0

const settle = async () => {
  await page.waitForLoadState('networkidle', { timeout: 15_000 }).catch(() => {})
  await page.waitForTimeout(1500)
}

async function snap(name, full = true) {
  await settle()
  await page.screenshot({ path: join(out, name), fullPage: full, type: 'jpeg', quality: 90 })
  console.log('saved', name)
}

/** One card of a page, found by its heading. */
const card = title => page.locator('main section').filter({ has: page.getByRole('heading', { name: title }) }).last()

async function snapCard(name, title) {
  await settle()
  await card(title).screenshot({ path: join(out, name), type: 'jpeg', quality: 90 })
  console.log('saved', name)
}

async function workspace(name) {
  await page.getByRole('banner').getByLabel('Workspace').selectOption({ label: name })
  await page.waitForTimeout(1000)
}

async function go(label) {
  await page.locator('aside').getByRole('link', { name: new RegExp('^' + label) }).click()
  await page.waitForTimeout(800)   // the page before may still be there, and the report has two main headings
  await page.getByRole('main').getByRole('heading', { level: 1 }).first().waitFor()
}

async function tab(name) {
  await page.getByRole('tab', { name: new RegExp('^' + name) }).click()
  await page.waitForTimeout(1500)
}

async function step(name, fn) {
  try { await fn() } catch (e) { skipped++; console.log('SKIPPED', name, '-', e.message.split('\n')[0]) }
}

await page.goto(SITE + '/login')
await page.getByRole('button', { name: 'Try the demo (read-only)' }).click()
await page.getByRole('heading', { name: /^Welcome/ }).waitFor()

// 1. The agent team, its checker and the stop switch
await workspace('Harbourline Estates')
await step('agents', async () => {
  await go('Agents')
  await card('What the agents may do').waitFor()
  await snap('agents-top.jpg', false)
  await snapCard('agents-control.jpg', 'What the agents may do')
})
await step('agents: a report that was approved', async () => {
  await card('Earlier tasks').getByRole('button', { name: /^Write a short report on the last 7 days/ }).first().click()
  await snapCard('agents-report.jpg', 'Result')
})
await step('agents: who is waiting', async () => {
  await card('Earlier tasks').getByRole('button', { name: /^Weekly report, and who is waiting/ }).first().click()
  await snapCard('agents-team.jpg', 'Result')
  await card('Result').getByText(/^What each agent did/).click()
  await snapCard('agents-steps.jpg', 'Result')
})
await step('agents: scores', async () => { await snapCard('agents-scores.jpg', 'How the agents are doing') })

// 2. GrowthDesk inside Claude
await step('claude card', async () => { await snapCard('claude-card.jpg', 'Use GrowthDesk from Claude') })

// 3. The morning briefing (the voice notes are for managers only, so the video draws them)
await step('assistant', async () => {
  await go('Assistant')
  await card('The briefing as it stands now').waitFor()
  await snap('assistant-top.jpg', false)
  await snapCard('assistant-now.jpg', 'The briefing as it stands now')
  await card('The last briefing').getByRole('button', { name: 'Show the email' }).click()
  await snapCard('assistant-last.jpg', 'The last briefing')
})

// 4. The war room, with the incident of 31 December
await workspace('Northpaw Treats')
await step('war room', async () => {
  await go('War room')
  await page.getByRole('list', { name: 'Automations' }).waitFor()
  await snap('war-room-top.jpg', false)
  await page.getByText(/^Closed \(\d+\)/).click()
  await page.getByRole('list', { name: 'Closed incidents' }).getByRole('button', { name: /Store webhooks failed for good/ }).first().click()
  await snapCard('war-room-incident.jpg', /^Incidents/)
  await page.getByText(/^Earlier pauses/).click()
  await snapCard('war-room-automations.jpg', /^Automations/)
})

// 5. The client pack
await workspace('Harbourline Estates')
await step('client pack', async () => {
  await go('Client packs')
  await page.getByRole('link', { name: /^Maple & Rowe Lettings/ }).click()
  await page.getByRole('tab', { name: 'Questions' }).waitFor()
  await snap('pack-questions.jpg', false)
  for (const [name, slug] of [['Comparison', 'comparison'], ['Costs', 'costs'], ['Handover', 'handover'], ['Report', 'report']]) {
    await tab(name)
    await snap(`pack-${slug}-top.jpg`, false)
    await snap(`pack-${slug}.jpg`)
  }
})

// Also new, for the "and more" slide
await step('content', async () => { await go('Content'); await snap('content.jpg', false) })
await step('research', async () => { await go('Research'); await snap('research.jpg', false) })

await browser.close()
console.log(skipped ? `done, but ${skipped} step(s) were skipped:` : 'done:', out)
