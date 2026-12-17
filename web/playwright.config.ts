import { defineConfig, devices } from '@playwright/test'

// Day 15: end-to-end tests of the built app against a fresh GrowthDesk stack (gateway on 8090, demo data seeded).
// The setup project enrols Ava's authenticator once; the other tests sign in with codes from that key.
export default defineConfig({
  testDir: './e2e',
  workers: 1,               // one shared database: the flows run one after another
  retries: 0,               // a retry would sign in again, and two-step sign-in can only be set up once per user
  timeout: 60_000,
  expect: { timeout: 15_000 },
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : 'list',
  use: {
    baseURL: 'http://127.0.0.1:4174',
    viewport: { width: 1440, height: 900 },   // wide enough for the inbox's contact panel
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
  },
  projects: [
    { name: 'setup', testMatch: /auth\.setup\.ts/, use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 900 } } },
    {
      name: 'chromium', testMatch: /\.spec\.ts/, dependencies: ['setup'],
      use: { ...devices['Desktop Chrome'], viewport: { width: 1440, height: 900 } },
    },
  ],
  webServer: {
    command: 'npm run preview -- --host 127.0.0.1 --port 4174 --strictPort',
    url: 'http://127.0.0.1:4174',
    reuseExistingServer: !process.env.CI,
  },
})
