import { defineConfig } from '../work/w03-src/web/node_modules/@playwright/test';

const evidenceDir = process.env.CAFE_QA_EVIDENCE_DIR || '../evidence/run-latest';

export default defineConfig({
  testDir: '.',
  testMatch: process.env.CAFE_QA_SPEC || 'connected-acceptance.spec.ts',
  fullyParallel: false,
  workers: 1,
  retries: 0,
  timeout: 120_000,
  outputDir: `${evidenceDir}/playwright-artifacts`,
  reporter: [
    ['list'],
    ['json', { outputFile: `${evidenceDir}/playwright-report.json` }],
  ],
  use: {
    baseURL: 'https://localhost:5443',
    ignoreHTTPSErrors: true,
    actionTimeout: 12_000,
    navigationTimeout: 15_000,
    trace: 'on',
    screenshot: 'on',
  },
});
