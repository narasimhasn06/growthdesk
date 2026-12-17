import { test as setup, expect } from '@playwright/test'
import { code, enterPassword, saveAvaKey, users } from './helpers'

// Day 15: Ava's first sign-in on a fresh stack. Her role needs two-step sign-in, so the page shows a key to add to an
// authenticator; the test reads it, answers with a code, sees the recovery codes, and keeps the key for the other tests.
setup('Ava turns on two-step sign-in', async ({ page }) => {
  await enterPassword(page, users.ava)
  await expect(page.getByText('Your role needs two-step sign-in')).toBeVisible()
  const key = (await page.locator('code').first().innerText()).trim()
  expect(key.length).toBeGreaterThan(10)
  saveAvaKey(key)

  await page.getByLabel('Code').fill(code(key))
  await page.getByRole('button', { name: 'Verify' }).click()
  await expect(page.getByText('Save these recovery codes')).toBeVisible()
  await expect(page.locator('ul.font-mono li')).toHaveCount(8)
  await page.getByRole('button', { name: "I've saved them" }).click()
  await expect(page.getByRole('heading', { name: 'Welcome, Ava Admin' })).toBeVisible()
})
