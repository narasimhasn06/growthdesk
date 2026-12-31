import { test, expect } from '@playwright/test'
import { chooseWorkspace, enterPassword, password, signInAva, signInVera, users } from './helpers'

// Day 15: the main journeys through the built app, against the real gateway and services with the demo data.

test.describe('signing in', () => {
  test('a wrong password is refused with a message', async ({ page }) => {
    await enterPassword(page, users.vera, 'Not-The-Password-1!')
    await expect(page.getByRole('alert')).toBeVisible()
    await expect(page).toHaveURL(/\/login$/)
  })

  test('a signed-out visitor is sent to the sign-in page', async ({ page }) => {
    await page.goto('/inbox')
    await expect(page).toHaveURL(/\/login$/)
  })

  test('Ava needs her authenticator code and sees all three businesses', async ({ page }) => {
    await signInAva(page)
    for (const name of ['Harbourline Estates', 'Northpaw Treats', 'Falcon Sports Academy'])
      await expect(page.getByRole('heading', { name, exact: true })).toBeVisible()
  })
})

test.describe('as Ava (admin)', () => {
  test.beforeEach(async ({ page }) => {
    await signInAva(page)
    await chooseWorkspace(page, 'Harbourline Estates')
  })

  test('the inbox opens a conversation with the reply box and the contact panel', async ({ page }) => {
    await page.getByRole('link', { name: /^Inbox/ }).first().click()
    const list = page.getByRole('region', { name: 'Conversations', exact: true })
    await list.getByRole('listitem').first().getByRole('button').click()
    const thread = page.getByRole('region', { name: 'Conversation', exact: true })
    await expect(thread.getByRole('form', { name: 'Reply' })).toBeVisible()
    await expect(thread.getByLabel('Reply by')).toBeVisible()
    const details = page.getByRole('complementary', { name: 'Contact details' })
    await expect(details.getByRole('heading', { name: 'Consent' })).toBeVisible()
  })

  test('the AI page runs the evaluation set with the rules', async ({ page }) => {
    await page.getByRole('link', { name: /^AI/ }).first().click()
    await expect(page.getByRole('heading', { name: 'AI assistant' })).toBeVisible()
    await page.getByRole('button', { name: 'Rules only' }).click()
    const evaluation = page.locator('section', { has: page.getByRole('heading', { name: 'Evaluation set' }) })
    await expect(evaluation.getByRole('cell', { name: 'rules', exact: true }).first()).toBeVisible({ timeout: 60_000 })
  })

  test('the agents page reaches the Python service', async ({ page }) => {
    await page.getByRole('link', { name: 'Agents' }).first().click()
    await expect(page.getByRole('heading', { name: 'AI agents', level: 1 })).toBeVisible()
    await expect(page.getByText('Connected', { exact: true })).toBeVisible()
    await expect(page.getByText('Off', { exact: true })).toBeVisible()   // no AI key on the test stack
    await expect(page.getByRole('button', { name: 'Run the AI test' })).toBeDisabled()
  })

  test('the knowledge base finds the passage that answers a question', async ({ page }) => {
    await page.getByRole('link', { name: 'Agents' }).first().click()
    await page.getByRole('button', { name: 'Add demo documents' }).click()
    await expect(page.getByRole('button', { name: 'Fees and services', exact: true })).toBeVisible()
    await page.getByLabel('Question').fill('What percentage is your sale fee?')
    await page.getByRole('button', { name: 'Ask', exact: true }).click()
    const result = page.getByRole('region', { name: 'Answer' })
    await expect(result.getByText('AI is off, so here are the closest passages.')).toBeVisible()
    await expect(result.getByText(/Our sale fee is 1\.2%/)).toBeVisible()
  })

  test('the agent team does a task and logs every step', async ({ page }) => {
    await page.getByRole('link', { name: 'Agents' }).first().click()
    await page.getByLabel('Task').fill('Weekly report, and who is waiting in the inbox?')
    await page.getByRole('button', { name: 'Start', exact: true }).click()
    const result = page.getByRole('region', { name: 'Result' })
    await expect(result.getByText('Done', { exact: true })).toBeVisible({ timeout: 30_000 })
    await expect(result.getByText('AI is off, so here is what each agent found.')).toBeVisible()
    await expect(result.getByText('Replies waiting for approval', { exact: true })).toBeVisible()   // the reporting agent's numbers
    await result.getByText(/^What each agent did/).click()
    await expect(result.getByText('The open conversations')).toBeVisible()
  })

  test('an agent asks first, and the switch stops them all', async ({ page }) => {
    await page.getByRole('link', { name: 'Agents' }).first().click()
    const control = page.locator('section', { has: page.getByRole('heading', { name: 'What the agents may do' }) })
    await expect(control.getByText('Switched on', { exact: true })).toBeVisible()
    await control.getByLabel('Reporting level').selectOption('ask')
    await page.getByLabel('Task').fill('Weekly report')
    await page.getByRole('button', { name: 'Start', exact: true }).click()
    const result = page.getByRole('region', { name: 'Result' })
    await expect(result.getByText('Weekly report', { exact: true })).toBeVisible()   // not the earlier task, which also has an offer
    const offer = result.getByRole('group', { name: /^Reporting: Send this report/ })
    await expect(offer.getByText('Waits for a yes')).toBeVisible({ timeout: 30_000 })
    await offer.getByRole('button', { name: 'Decline' }).click()
    await expect(offer.getByText(/^Declined by/)).toBeVisible()

    await control.getByRole('button', { name: 'Stop all agents' }).click()
    await expect(control.getByText(/^Stopped by/)).toBeVisible()
    await expect(page.getByRole('button', { name: 'Stopped', exact: true })).toBeDisabled()
    await control.getByRole('button', { name: 'Start the agents' }).click()
    await expect(control.getByText('Switched on', { exact: true })).toBeVisible()
  })

  test('the scores count the work the agents did', async ({ page }) => {
    await page.getByRole('link', { name: 'Agents' }).first().click()
    const scores = page.locator('section', { has: page.getByRole('heading', { name: 'How the agents are doing' }) })
    await expect(scores.getByRole('columnheader', { name: 'Asked for by triage' })).toBeVisible()
    // the tests above gave the reporting agent two tasks, and one of its reports was declined
    const reporting = scores.getByRole('row', { name: /^Reporting/ })
    await expect(reporting.getByRole('cell').nth(0)).toHaveText(/^[1-9]/)
    await scores.getByLabel('Period').selectOption('7')
    await expect(reporting.getByRole('cell').nth(0)).toHaveText(/^[1-9]/)
    await expect(scores.getByText('Changes to the prompts')).toBeVisible()
  })

  test('bookings and calls show the diary and the call list', async ({ page }) => {
    await page.getByRole('link', { name: 'Bookings' }).first().click()
    await expect(page.getByRole('heading', { name: 'Bookings', level: 1 })).toBeVisible()
    await expect(page.getByRole('button', { name: 'Next week' })).toBeVisible()
    await expect(page.getByText(/\d+ upcoming/)).toBeVisible()   // the demo diary has bookings
    await page.getByRole('link', { name: 'Calls' }).first().click()
    await expect(page.getByRole('heading', { name: 'Calls', level: 1 })).toBeVisible()
    await expect(page.getByRole('heading', { name: "Today's call list" })).toBeVisible()
    await expect(page.getByRole('heading', { name: 'Recent calls' })).toBeVisible()
  })

  test('the assistant shows the briefing, and an event can be added, changed and deleted', async ({ page }) => {
    await page.getByRole('link', { name: 'Assistant' }).first().click()
    await expect(page.getByRole('heading', { name: 'Assistant', level: 1 })).toBeVisible()
    await expect(page.getByRole('heading', { name: 'The briefing as it stands now' })).toBeVisible()
    // Day 32: the owner's cards
    await expect(page.getByRole('heading', { name: 'Weekly finance report' })).toBeVisible()
    await expect(page.getByRole('heading', { name: 'Voice notes to Asana' })).toBeVisible()
    const title = `Accountant ${Date.now()}`
    await page.getByRole('button', { name: 'Add an event' }).click()
    await page.getByLabel('What').fill(title)
    await page.getByLabel('Day', { exact: true }).fill(new Date(Date.now() + 3 * 86_400_000).toISOString().slice(0, 10))
    await page.getByLabel('Starts at').fill('10:00')
    await page.getByRole('button', { name: 'Save' }).click()
    const row = page.getByRole('listitem').filter({ hasText: title })
    await expect(row).toContainText('10am')
    await expect(row).toContainText('Reminder to come')
    await row.getByRole('button', { name: `Change ${title}` }).click()
    await expect(page.getByLabel('Starts at')).toHaveValue('10:00')
    await page.getByLabel('Starts at').fill('11:30')
    await page.getByRole('button', { name: 'Save' }).click()
    await expect(row).toContainText('11:30am')
    await row.getByRole('button', { name: `Delete ${title}` }).click()
    await row.getByRole('button', { name: 'Yes, delete' }).click()
    await expect(row).toHaveCount(0)
  })

  // Day 33. Seven weeks ahead, so a run on a stack in use stays out of the way; works with and without an AI key
  test('a week of content is planned, written, approved, and a draft again after an edit', async ({ page }) => {
    await page.getByRole('link', { name: 'Content' }).first().click()
    await expect(page.getByRole('heading', { name: 'Weekly rhythm' })).toBeVisible()
    for (let i = 0; i < 7; i++) await page.getByRole('button', { name: 'The week after' }).click()
    await page.getByRole('button', { name: 'Plan this week' }).click()
    const week = page.getByRole('list', { name: 'The week' })
    await expect(week.getByRole('button')).toHaveCount(4)
    await week.getByRole('button').first().click()
    const edit = page.getByRole('button', { name: /^(Edit|Write it)$/ })
    await edit.click({ timeout: 60_000 })   // it is there once the worker has been
    const save = async (text: string) => {
      await page.getByLabel('Caption').fill(text)
      await page.getByRole('button', { name: 'Save', exact: true }).click()
      await expect(page.getByText(text)).toBeVisible()
    }
    await save(`Curtains open, lamps on. ${Date.now()}`)
    await page.getByRole('button', { name: 'Approve' }).click()
    await expect(week.getByRole('button').first()).toContainText('Approved')
    await edit.click()
    await save(`Lamps on, curtains open. ${Date.now()}`)
    await expect(week.getByRole('button').first()).toContainText('To check')
  })

  test('a clip is chosen by hand, approved, a draft again after an edit, and in the cut list', async ({ page }) => {
    await page.getByRole('link', { name: 'Content' }).first().click()
    await page.getByRole('tab', { name: 'Short clips' }).click()
    const time = (s: number) => `00:00:${String(s).padStart(2, '0')},000`
    const srt = Array.from({ length: 5 }, (_, i) => `${i + 1}\n${time(i * 9)} --> ${time(i * 9 + 9)}\nThis is sentence ${i + 1} of the test.`).join('\n\n')
    await page.getByRole('button', { name: 'Add a video' }).click()
    await page.getByLabel('Name of the video').fill('Test walkthrough')
    await page.getByLabel(/^Subtitles/).setInputFiles({ name: 'test.srt', mimeType: 'text/plain', buffer: Buffer.from(srt) })
    await page.getByRole('button', { name: 'Add and choose clips' }).click()
    await expect(page.getByText('AI is off, so nobody has chosen clips.')).toBeVisible({ timeout: 30_000 })   // no AI key on the test stack
    await page.getByRole('button', { name: 'Add a clip' }).click()
    await page.getByLabel('Last sentence').selectOption('1')
    await expect(page.getByText('a clip lasts 15 to 60')).toBeVisible()
    await expect(page.getByRole('button', { name: 'Save' })).toBeDisabled()
    await page.getByLabel('Last sentence').selectOption('3')
    await page.getByLabel('Title').fill('Three sentences')
    await page.getByLabel(/^Hook/).fill('What is a test?')
    await page.getByLabel(/^Caption/).fill('Three sentences of a test.')
    await page.getByRole('button', { name: 'Save' }).click()
    const clip = page.getByRole('list', { name: 'Clips' }).getByRole('listitem')
    await expect(clip.getByText('This is sentence 1 of the test. This is sentence 2')).toBeVisible()
    await expect(page.getByRole('button', { name: 'Download cut list' })).toBeDisabled()
    await clip.getByRole('button', { name: 'Approve' }).click()
    await expect(clip.getByText('Approved', { exact: true })).toBeVisible()
    await clip.getByRole('button', { name: 'Edit' }).click()
    await clip.getByLabel(/^Hook/).fill('Why test?')
    await clip.getByRole('button', { name: 'Save' }).click()
    await expect(clip.getByText('To check')).toBeVisible()
    await clip.getByRole('button', { name: 'Approve' }).click()
    const file = page.waitForEvent('download')
    await page.getByRole('button', { name: 'Download cut list' }).click()
    expect((await file).suggestedFilename()).toBe('test-walkthrough-cutlist.json')
  })

  // Day 35: the invented website and competitors of the demo are read without a network, and there is no AI key on this stack
  test('a website check shows its findings, and one can be set aside', async ({ page }) => {
    await page.getByRole('link', { name: 'Research' }).first().click()
    await expect(page.getByRole('heading', { name: /harbourline-estates\.example/ })).toBeVisible()
    await page.getByRole('button', { name: 'Check it now' }).click()
    const findings = page.getByRole('list', { name: 'Findings' })
    const hidden = findings.getByRole('listitem').filter({ hasText: 'The page asks search engines to leave it out' })
    await expect(hidden).toContainText('robots meta tag: “noindex”')
    await expect(findings).toContainText('Answer 404, linked from /')
    await hidden.getByRole('button', { name: 'Set aside' }).click()
    await expect(hidden).toHaveCount(0)
    await expect(page.getByText('Set aside (1)')).toBeVisible()
    await page.getByRole('button', { name: 'Add a website' }).click()
    await page.getByLabel(/^Address/).fill('http://localhost:8090')
    await page.getByRole('button', { name: 'Add and check' }).click()
    await expect(page.getByRole('alert')).toBeVisible()
  })

  test('the competitors are read and every changed line is shown', async ({ page }) => {
    await page.getByRole('link', { name: 'Research' }).first().click()
    await page.getByRole('tab', { name: 'Competitors' }).click()
    await expect(page.getByRole('list', { name: 'Competitors' })).toContainText('Copperfield Homes')
    await page.getByRole('button', { name: 'Read them now' }).click()
    await expect(page.getByText('AI is off, so there is no summary. The lines that changed are below.')).toBeVisible()
    await page.getByText('Every line that changed').click()
    await expect(page.getByText(/^Compared with the week of/).first()).toBeVisible()
  })

  // Day 36. A sample refund fails for good, through the real queue
  test('the war room: a failure opens an incident, the replay solves it, and it is closed with its cause', async ({ page }) => {
    await chooseWorkspace(page, 'Northpaw Treats')
    await page.getByRole('link', { name: /^War room/ }).first().click()
    await page.getByRole('button', { name: 'Make a sample failure' }).click()
    const open = page.getByRole('list', { name: 'Open incidents' })
    await open.getByRole('button', { name: /Store webhooks failed for good/ }).click()
    await expect(open.getByText('Still failed').first()).toBeVisible()
    await page.getByRole('button', { name: /^Replay refunds/ }).first().click()
    await expect(page.getByText('1 delivery is back in the queue').first()).toBeVisible()
    await expect(open.getByText('Solved').first()).toBeVisible({ timeout: 30_000 })
    await open.getByRole('button', { name: 'Close it' }).click()
    await open.getByLabel(/^What was the cause/).fill('The refund overtook its order.')
    await open.getByRole('button', { name: 'Close the incident' }).click()
    await expect(page.getByRole('heading', { name: 'Incidents: none open' })).toBeVisible()
  })

  test('the war room: a journey is paused with a reason and resumed', async ({ page }) => {
    await page.getByRole('link', { name: /^War room/ }).first().click()
    const list = page.getByRole('list', { name: 'Automations' })
    await list.getByRole('button', { name: 'Pause Journey: Review request' }).click()
    await page.getByLabel(/^Why/).fill('The review link is wrong')
    await page.getByRole('button', { name: 'Pause it' }).click()
    await expect(list.getByRole('listitem').filter({ hasText: 'Journey: Review request' })).toContainText('The review link is wrong')
    await page.getByRole('link', { name: 'Journeys' }).first().click()
    await expect(page.getByText('Paused in the War room').first()).toBeVisible()
    await page.getByRole('link', { name: /^War room/ }).first().click()
    await page.getByRole('button', { name: 'Resume Journey: Review request' }).click()
    await expect(page.getByText(/^Journey: Review request resumed\./)).toBeVisible()
  })

  test('a client pack: answers lead to a comparison, a choice, a ticked item and a report without the menu', async ({ page }) => {
    await page.getByRole('link', { name: 'Client packs' }).first().click()
    await expect(page.getByRole('list', { name: 'Client packs' })).toContainText('Maple & Rowe Lettings')
    await page.getByRole('button', { name: 'New client pack' }).click()
    await page.getByRole('textbox', { name: /^Client/ }).fill('Browser Test Bakery')
    await page.getByRole('button', { name: 'Start' }).click()
    await expect(page.getByRole('heading', { name: 'Browser Test Bakery', level: 1 })).toBeVisible()
    await page.getByLabel(/^Where are most of your customers/).selectOption('GB')
    await page.getByLabel(/^Do you have a CRM/).selectOption('keep')
    await page.getByLabel('Email', { exact: true }).check()
    await page.getByLabel(/^How many events start an automation/).fill('300')
    await page.getByLabel(/^How many actions/).fill('2')
    await page.getByLabel(/^How many emails/).fill('2000')
    await page.getByLabel(/^Where may your customers/).selectOption('any')
    await page.getByLabel(/^Who looks after the system/).selectOption('nobody')
    await expect(page.getByText('Everything is saved.')).toBeVisible()

    await page.getByRole('tab', { name: 'Comparison' }).click()
    await expect(page.getByText('By the rules, Make fits best.')).toBeVisible()
    await page.getByRole('button', { name: 'Choose Make' }).click()
    await page.getByLabel(/^Why this one/).fill('The owner can change it herself')
    await page.getByRole('button', { name: 'Choose', exact: true }).click()
    await expect(page.getByRole('heading', { name: 'Your choice' })).toBeVisible()

    await page.getByRole('tab', { name: 'Costs' }).click()
    await expect(page.getByRole('row', { name: /^Together/ })).toContainText('$21.00')   // Make 12 + Brevo 9
    await expect(page.getByRole('list', { name: 'Prices' })).toContainText('Read on 31 Dec 2026')

    await page.getByRole('tab', { name: 'Handover' }).click()
    await page.getByRole('button', { name: /^Done: The client can sign in to the domain/ }).click()
    await page.getByLabel(/^Where it is registered/).fill('At their registrar')
    await page.getByRole('button', { name: 'Mark as done' }).click()
    await expect(page.getByRole('list', { name: 'Domain' })).toContainText('At their registrar · Ava Admin')

    await page.getByRole('tab', { name: 'Report' }).click()
    const report = page.getByRole('article', { name: 'Report' })
    await expect(report.getByRole('heading', { name: 'Recommendation: Make' })).toBeVisible()
    await page.emulateMedia({ media: 'print' })
    await expect(report).toBeVisible()
    await expect(page.getByRole('banner')).toBeHidden()
    await expect(page.getByRole('button', { name: 'Print or save as PDF' })).toBeHidden()
    await page.emulateMedia({ media: 'screen' })

    await page.getByRole('button', { name: 'Delete pack' }).click()
    await page.getByRole('button', { name: 'Delete it' }).click()
    await expect(page.getByRole('heading', { name: 'Client packs', level: 1 })).toBeVisible()
    await expect(page.getByRole('list', { name: 'Client packs' })).not.toContainText('Browser Test Bakery')
  })

  test('the pipeline and contacts load', async ({ page }) => {
    await page.getByRole('link', { name: 'Pipeline' }).first().click()
    await expect(page.getByRole('heading', { name: 'Harbourline Estates pipeline' })).toBeVisible()
    await page.getByRole('link', { name: 'Contacts' }).first().click()
    await expect(page.getByRole('heading', { name: 'Contacts', level: 1 })).toBeVisible()
  })

  test('the dark theme sticks after a reload', async ({ page }) => {
    await page.getByLabel('Theme').selectOption('dark')
    await expect(page.locator('html')).toHaveClass(/dark/)
    await page.reload()
    await expect(page.locator('html')).toHaveClass(/dark/)
    await page.getByLabel('Theme').selectOption('light')
  })
})

test.describe('as Vera (viewer)', () => {
  test('she can read a conversation but not reply', async ({ page }) => {
    await signInVera(page)
    await chooseWorkspace(page, 'Harbourline Estates')
    await page.getByRole('link', { name: /^Inbox/ }).first().click()
    await page.getByRole('region', { name: 'Conversations', exact: true }).getByRole('listitem').first().getByRole('button').click()
    await expect(page.getByText("Your role in this workspace is read-only, so you can't reply.")).toBeVisible()
  })

  test('she reads the war room and has no buttons to pause, replay or write', async ({ page }) => {
    await signInVera(page)
    await chooseWorkspace(page, 'Northpaw Treats')
    await page.getByRole('link', { name: /^War room/ }).first().click()
    await expect(page.getByRole('list', { name: 'Automations' })).toContainText('Store webhooks')
    await expect(page.getByRole('button', { name: /^(Pause|Resume|Replay|Make a sample|Write one down)/ })).toHaveCount(0)
  })

  test('she reads a client pack and has nothing to fill in, choose, tick or delete', async ({ page }) => {
    await signInVera(page)
    await chooseWorkspace(page, 'Harbourline Estates')
    await page.getByRole('link', { name: 'Client packs' }).first().click()
    await expect(page.getByRole('button', { name: 'New client pack' })).toHaveCount(0)
    await page.getByRole('link', { name: /^Maple & Rowe Lettings/ }).click()
    await expect(page.getByText('Copying enquiries from the portals into the program.')).toBeVisible()
    for (const tab of ['Questions', 'Comparison', 'Handover']) {
      await page.getByRole('tab', { name: tab }).click()
      await expect(page.getByRole('main').getByRole('textbox')).toHaveCount(0)
      await expect(page.getByRole('button', { name: /^(Choose|Done|Not needed|Open again|Delete)/ })).toHaveCount(0)
    }
    await page.getByRole('tab', { name: 'Report' }).click()
    await expect(page.getByRole('heading', { name: 'Recommendation: Own build, like GrowthDesk' })).toBeVisible()
  })

  test('she can read the assistant but change nothing', async ({ page }) => {
    await signInVera(page)
    await chooseWorkspace(page, 'Harbourline Estates')
    await page.getByRole('link', { name: 'Assistant' }).first().click()
    await expect(page.getByRole('heading', { name: 'The briefing as it stands now' })).toBeVisible()
    await expect(page.getByRole('button', { name: 'Add an event' })).toHaveCount(0)
    await expect(page.getByRole('button', { name: 'Send briefing now' })).toHaveCount(0)
    await expect(page.getByRole('heading', { name: 'Weekly finance report' })).toHaveCount(0)   // Day 32: managers only
    await expect(page.getByRole('heading', { name: 'Voice notes to Asana' })).toHaveCount(0)
    await expect(page.getByRole('checkbox')).toHaveCount(0)
  })

  test('she can read the content calendar but change nothing', async ({ page }) => {
    await signInVera(page)
    await chooseWorkspace(page, 'Harbourline Estates')
    await page.getByRole('link', { name: 'Content' }).first().click()
    await expect(page.getByRole('heading', { name: 'What the AI may say about the business' })).toBeVisible()
    for (const name of ['Plan this week', 'Change the rhythm', 'Change the facts'])
      await expect(page.getByRole('button', { name })).toHaveCount(0)
    await page.getByRole('tab', { name: 'Short clips' }).click()
    await expect(page.getByRole('heading', { name: 'Test walkthrough' })).toBeVisible()   // from Ava's test
    for (const name of ['Add a video', 'Add a clip', 'Remove video', 'Approve', 'Edit', 'Skip'])
      await expect(page.getByRole('button', { name, exact: true })).toHaveCount(0)
  })

  test('she can read the research but change nothing', async ({ page }) => {
    await signInVera(page)
    await chooseWorkspace(page, 'Harbourline Estates')
    await page.getByRole('link', { name: 'Research' }).first().click()
    await expect(page.getByRole('list', { name: 'Findings' })).toBeVisible()   // from Ava's test
    for (const name of ['Add a website', 'Check again', 'Remove website', 'Set aside'])
      await expect(page.getByRole('button', { name, exact: true })).toHaveCount(0)
    await page.getByRole('tab', { name: 'Competitors' }).click()
    await expect(page.getByRole('list', { name: 'Competitors' })).toContainText('Quayside Property')
    for (const name of ['Read them now', 'Add a competitor', /^Change/])
      await expect(page.getByRole('button', { name })).toHaveCount(0)
    await expect(page.getByRole('checkbox')).toHaveCount(0)
  })

  test('on a phone the bottom bar replaces the side menu', async ({ page }) => {
    await page.setViewportSize({ width: 390, height: 844 })
    await signInVera(page)
    const bar = page.getByRole('navigation', { name: 'Main' })
    await expect(bar).toBeVisible()
    await bar.getByRole('link', { name: 'Calls' }).click()
    await expect(page.getByRole('heading', { name: 'Calls', level: 1 })).toBeVisible()
    await bar.getByRole('button', { name: /^More/ }).click()   // Day 35: the other pages
    const more = page.getByRole('navigation', { name: 'More pages' })
    await more.getByRole('link', { name: 'Research' }).click()
    await expect(page.getByRole('heading', { name: 'Research', level: 1 })).toBeVisible()
    await expect(more).toHaveCount(0)
  })
})

// Day 30: Claude's way in, up to the moment Claude gets its code (the .NET tests go on from there)
test('Claude asks to be let in: sign in first, a viewer can only allow reading, and Disconnect ends it', async ({ page }) => {
  const ask = (back: string) => '/connect?' + new URLSearchParams({
    response_type: 'code', client_id: 'https://claude.ai/oauth/e2e', redirect_uri: back, state: 'e2e',
    code_challenge: 'A'.repeat(43), code_challenge_method: 'S256',
  })
  await page.route('https://claude.ai/**', r => r.fulfill({ status: 200, body: 'Back in Claude' }))   // nothing leaves this machine

  await page.goto(ask('https://claude.ai/api/mcp/auth_callback'))
  await page.getByLabel('Email').fill(users.vera)
  await page.getByLabel('Password').fill(password)
  await page.getByRole('button', { name: 'Sign in', exact: true }).click()
  await expect(page.getByRole('heading', { name: 'Connect Claude to GrowthDesk?' })).toBeVisible()
  await expect(page.getByRole('radio', { name: 'Read, and make changes' })).toBeDisabled()
  await page.getByRole('combobox', { name: 'Workspace' }).selectOption('harbourline')
  await page.getByRole('button', { name: 'Allow', exact: true }).click()
  await page.waitForURL(/claude\.ai\/api\/mcp\/auth_callback\?state=e2e&code=/)

  await page.goto(ask('https://evil.example/callback'))
  await expect(page.getByRole('heading', { name: "This request can't be used" })).toBeVisible()
  await page.waitForLoadState('networkidle')

  await page.goto('/agents')
  const mine = page.getByRole('list', { name: 'Your connections' }).getByRole('listitem').filter({ hasText: 'Claude in Harbourline Estates' })
  await expect(mine.first()).toContainText('Read only')
  const before = await mine.count()
  await mine.first().getByRole('button', { name: 'Disconnect' }).click()
  await expect(mine).toHaveCount(before - 1)
})
