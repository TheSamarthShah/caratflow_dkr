import { defineConfig, devices } from '@playwright/test';

/**
 * One worker, tests in file order: every test works on the same shop database and the same day's sums strip, like
 * the counters of one shop. No retries: a test that passes only sometimes is a finding, not noise.
 */
export default defineConfig({
  testDir: './tests',
  fullyParallel: false,
  workers: 1,
  retries: 0,
  forbidOnly: true,
  timeout: 120_000,
  expect: { timeout: 15_000 },
  outputDir: './test-results/output',
  reporter: [['list'], ['json', { outputFile: './test-results/results.json' }], ['html', { open: 'never', outputFolder: './playwright-report' }]],
  globalSetup: './tests/support/global-setup.ts',
  use: {
    baseURL: process.env.E2E_BASE_URL,
    // The test certificate is self-signed and made per run; HTTPS itself is real (the refresh cookie is Secure).
    ignoreHTTPSErrors: true,
    viewport: { width: 1366, height: 768 },
    locale: 'en-IN',
    timezoneId: 'Asia/Kolkata',
    trace: 'retain-on-failure',
    screenshot: 'only-on-failure',
    actionTimeout: 15_000,
  },
  projects: [{ name: 'chromium', use: { ...devices['Desktop Chrome'], viewport: { width: 1366, height: 768 } } }],
});
