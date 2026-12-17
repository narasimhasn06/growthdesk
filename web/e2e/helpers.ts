import { readFileSync, writeFileSync, mkdirSync, existsSync } from 'node:fs'
import { dirname, join } from 'node:path'
import { fileURLToPath } from 'node:url'
import { expect, type Page } from '@playwright/test'
import { TOTP } from 'otpauth'

/** Day 15: shared sign-in for the end-to-end tests. They run against a fresh stack (CI, or scripts\day15-e2e.ps1),
 *  where the seeded users still have no authenticator: the setup step enrols Ava once and keeps her key here. */
export const password = process.env.E2E_PASSWORD ?? 'Ci-Only-Seed-Passw0rd!'
export const users = {
  ava: 'admin@growthdesk.test',
  vera: 'viewer@growthdesk.test',
} as const

const here = dirname(fileURLToPath(import.meta.url))
const keyFile = join(here, '.auth', 'ava-totp.txt')

export function saveAvaKey(key: string) {
  mkdirSync(dirname(keyFile), { recursive: true })
  writeFileSync(keyFile, key.replace(/\s/g, ''), 'utf8')
}

export function code(key: string) {
  return new TOTP({ secret: key.replace(/\s/g, ''), digits: 6, period: 30 }).generate()
}

/** Password step only: for the viewer, or the first part of a two-step sign-in. */
export async function enterPassword(page: Page, email: string, pw = password) {
  await page.goto('/login')
  await page.getByLabel('Email').fill(email)
  await page.getByLabel('Password').fill(pw)
  await page.getByRole('button', { name: 'Sign in', exact: true }).click()
}

export async function signInVera(page: Page) {
  await enterPassword(page, users.vera)
  await expect(page.getByRole('heading', { name: 'Welcome, Vera Viewer' })).toBeVisible()
}

/** Ava (Admin) with her authenticator code. Needs the setup step to have run first. */
export async function signInAva(page: Page) {
  if (!existsSync(keyFile)) throw new Error('Run the setup project first: Ava has no authenticator key yet.')
  const key = readFileSync(keyFile, 'utf8').trim()
  await enterPassword(page, users.ava)
  await page.getByLabel('Code').fill(code(key))
  await page.getByRole('button', { name: 'Verify' }).click()
  await expect(page.getByRole('heading', { name: 'Welcome, Ava Admin' })).toBeVisible()
}

/** Picks a workspace in the header switcher. */
export async function chooseWorkspace(page: Page, name: string) {
  await page.getByRole('banner').getByLabel('Workspace').selectOption({ label: name })
}
