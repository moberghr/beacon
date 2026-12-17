import { defineConfig, devices } from '@playwright/test';

const port = 5273;

/**
 * Browser tests of what jsdom cannot show: the layout at each shell width, native dialogs (focus, the inert page, the
 * top layer) and an accessibility scan. They run against the mocked API (`npm run dev:mock`): no backend, no database.
 */
export default defineConfig({
  testDir: './e2e',
  fullyParallel: true,
  forbidOnly: !!process.env.CI,
  retries: process.env.CI ? 1 : 0,
  reporter: process.env.CI ? [['list'], ['html', { open: 'never' }]] : 'list',
  use: {
    baseURL: `http://localhost:${port}/beacon/`,
    trace: 'retain-on-failure',
    reducedMotion: 'reduce',
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'] } }],
  webServer: {
    command: `npm run dev:mock -- --port ${port} --strictPort`,
    url: `http://localhost:${port}/beacon/`,
    reuseExistingServer: !process.env.CI,
    timeout: 120_000,
  },
});
