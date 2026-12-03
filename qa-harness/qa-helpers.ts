import { expect, type BrowserContext, type Page } from '../work/w03-src/web/node_modules/@playwright/test';
import * as fs from 'node:fs';
import * as path from 'node:path';
import * as crypto from 'node:crypto';
import { execFileSync } from 'node:child_process';

export const HARNESS_DIR = __dirname;
export const ROOT_DIR = path.resolve(HARNESS_DIR, '..');
export const EVIDENCE_DIR = process.env.CAFE_QA_EVIDENCE_DIR || path.join(ROOT_DIR, 'evidence', 'run-latest');
export const SESSIONS_DIR = path.join(ROOT_DIR, 'runtime', 'sessions');
export const DIST_DIR = process.env.CAFE_DIST_OPERATIONAL_DIR
  || path.resolve(ROOT_DIR, 'work', 'w03-src', 'web', 'dist-operational');

export const BASE_URL = 'https://localhost:5443';
export const BRANCH_ID = process.env.CAFE_TEST_BRANCH_ID || '';
export const SECOND_BRANCH_ID = process.env.CAFE_TEST_SECOND_BRANCH_ID || '';
export const MANILA_DATE = process.env.CAFE_TEST_MANILA_DATE || '';
export const OWNER_USER = process.env.CAFE_TEST_OWNER_USER || 'ci-owner';
export const OWNER_PASSWORD = process.env.CAFE_TEST_OWNER_PASSWORD || '';
export const OPERATOR_PASSWORD = process.env.CAFE_TEST_OPERATOR_PASSWORD || '';

export function ensureDirs() {
  fs.mkdirSync(EVIDENCE_DIR, { recursive: true });
  fs.mkdirSync(SESSIONS_DIR, { recursive: true });
}

export function queryDbSnapshot(): any {
  const out = execFileSync('python3', [path.join(HARNESS_DIR, 'query_stage_db.py'), 'snapshot'], {
    encoding: 'utf-8',
  });
  return JSON.parse(out);
}

export function querySql(sql: string): string {
  return execFileSync('python3', [path.join(HARNESS_DIR, 'query_stage_db.py'), '--sql', sql], {
    encoding: 'utf-8',
  }).trim();
}

export async function attachStaticOperationalBundle(context: BrowserContext): Promise<void> {
  await context.route('**/*', async (route) => {
    const req = route.request();
    const method = req.method();
    const url = new URL(req.url());
    if (
      url.origin === BASE_URL
      && (method === 'GET' || method === 'HEAD')
      && (url.pathname === '/' || url.pathname === '/index.html' || /^\/assets\/[A-Za-z0-9._-]+$/.test(url.pathname))
    ) {
      const rel = url.pathname === '/' ? 'index.html' : url.pathname.replace(/^\//, '');
      const fullPath = path.resolve(DIST_DIR, rel);
      if (fullPath.startsWith(path.resolve(DIST_DIR)) && fs.existsSync(fullPath) && fs.statSync(fullPath).isFile()) {
        const ext = path.extname(fullPath).toLowerCase();
        const contentType = ext === '.html'
          ? 'text/html; charset=utf-8'
          : ext === '.js'
            ? 'application/javascript; charset=utf-8'
            : ext === '.css'
              ? 'text/css; charset=utf-8'
              : 'application/octet-stream';
        await route.fulfill({
          status: 200,
          contentType,
          body: fs.readFileSync(fullPath),
        });
        return;
      }
    }
    await route.continue();
  });
}

export async function openPage(context: BrowserContext): Promise<Page> {
  const page = await context.newPage();
  page.on('dialog', (d) => void d.accept());
  return page;
}

export async function loginViaUi(page: Page, username: string, password: string): Promise<void> {
  await page.goto(`${BASE_URL}/#/login`);
  await expect(page.getByRole('heading', { name: 'Welcome to your workspace.' })).toBeVisible();
  await page.getByLabel('Username').fill(username);
  await page.getByLabel('Password').fill(password);
  const loginRespPromise = page.waitForResponse(
    (r) => r.url().includes('/api/v1/auth/login') && r.request().method() === 'POST',
    { timeout: 15_000 },
  );
  await page.getByRole('button', { name: 'Sign in' }).click();
  const loginResp = await loginRespPromise;
  if (loginResp.status() !== 200) {
    const body = await loginResp.text().catch(() => '');
    throw new Error(`UI login failed for ${username}: HTTP ${loginResp.status()} ${body}`);
  }
  await expect(page.getByRole('button', { name: 'Sign out' })).toBeVisible({ timeout: 15_000 });
}

function escapeRegex(value: string): string {
  return value.replace(/[.*+?^${}()|[\]\\]/g, '\\$&');
}

export async function selectOptionContaining(page: Page, selectLabel: string, substring: string): Promise<string> {
  const select = page.getByRole('combobox', { name: selectLabel, exact: true });
  await expect(select).toBeVisible();
  let matched = '';
  await expect.poll(async () => {
    matched = await select.evaluate((el, needle) => {
      const s = el as HTMLSelectElement;
      const opt = Array.from(s.options).find((o) => o.value && o.text.includes(needle));
      return opt ? opt.value : '';
    }, substring);
    return matched;
  }, { message: `Expected option containing "${substring}" in "${selectLabel}"`, timeout: 10_000 }).not.toBe('');
  await select.selectOption(matched);
  return matched;
}

export async function createRoleViaUi(page: Page, roleName: string, grants: [string, string][]): Promise<void> {
  await page.getByRole('button', { name: 'New role' }).click();
  await page.getByLabel('Role name').fill(roleName);
  for (const [feature, action] of grants) {
    const labelText = action === 'outbox.read' ? 'Read committed outbox' : action;
    const row = page.locator('form .matrix label')
      .filter({ has: page.locator(':scope > span:nth-child(1)', { hasText: new RegExp(`^${escapeRegex(feature)}$`) }) })
      .filter({ has: page.locator(':scope > span:nth-child(2)', { hasText: new RegExp(`^\\s*${escapeRegex(labelText)}\\s*$`) }) });
    await row.locator('input[type="checkbox"]').check();
  }
  await page.getByRole('button', { name: 'Create role' }).click();
  await expect(page.getByText('Change accepted by server; refreshing authorized state.')).toBeVisible();
}

export async function createUserViaUi(page: Page, username: string, displayName: string, password: string, roleName: string): Promise<void> {
  await page.getByLabel('Username').fill(username);
  await page.getByLabel('Display name').fill(displayName);
  await page.getByLabel('Initial password').fill(password);
  await page.getByLabel('Role', { exact: true }).selectOption({ label: roleName });
  await page.getByRole('button', { name: 'Create user' }).click();
  await expect(page.getByText('Change accepted by server; refreshing authorized state.')).toBeVisible();
  await expect(page.locator('.rows strong', { hasText: displayName })).toBeVisible();
}

export async function issueAndPairViaUi(
  ownerPage: Page,
  operatorPage: Page,
  operatorOptionText: string,
  terminalOptionText: string,
  deviceLabel: string,
): Promise<{ deviceId: string }> {
  await ownerPage.goto(`${BASE_URL}/#/devices`);
  await expect(ownerPage.getByRole('heading', { name: 'Issue named device' })).toBeVisible();
  await selectOptionContaining(ownerPage, 'Device operator', operatorOptionText);
  await selectOptionContaining(ownerPage, 'Enabled terminal', terminalOptionText);
  await ownerPage.getByLabel('Device label').fill(deviceLabel);
  await ownerPage.getByRole('button', { name: 'Issue pairing credential' }).click();

  const credInput = ownerPage.getByLabel('Issued pairing credential');
  await expect(credInput).toBeVisible({ timeout: 10_000 });
  const rawToken = await credInput.inputValue();
  const deviceId = rawToken.split('.')[0];
  expect(deviceId).toMatch(/^[0-9a-f-]{36}$/i);
  await ownerPage.getByRole('button', { name: 'Hide credential' }).click();

  await operatorPage.goto(`${BASE_URL}/#/devices`);
  await expect(operatorPage.getByRole('heading', { name: 'Pair this browser' })).toBeVisible();
  await operatorPage.getByLabel('Pairing credential').fill(rawToken);
  await operatorPage.getByRole('button', { name: 'Pair device' }).click();
  await expect(operatorPage.getByText('Device pairing confirmed by server.')).toBeVisible({ timeout: 10_000 });
  await expect(operatorPage.getByText('Terminal access confirmed by server.')).toBeVisible({ timeout: 10_000 });
  return { deviceId };
}

export async function getCsrf(context: BrowserContext): Promise<string> {
  const res = await context.request.get(`${BASE_URL}/api/v1/auth/csrf`);
  expect(res.status()).toBe(200);
  const { token } = await res.json();
  return token;
}

export async function postBusinessApi(
  context: BrowserContext,
  branchId: string,
  module: 'sales' | 'erp' | 'people' | 'documents',
  action: string,
  body: Record<string, unknown>,
): Promise<{ status: number; body: any }> {
  const token = await getCsrf(context);
  const res = await context.request.post(`${BASE_URL}/api/v1/business/branches/${branchId}/${module}/${action}`, {
    headers: { 'X-CSRF-TOKEN': token },
    data: body,
  });
  const ct = res.headers()['content-type'] || '';
  const respBody = ct.includes('application/json') ? await res.json() : await res.text();
  return { status: res.status(), body: respBody };
}

export function manilaDatetimeLocal(offsetMinutes: number): string {
  const d = new Date(Date.now() + offsetMinutes * 60_000 + 8 * 3600_000);
  return d.toISOString().slice(0, 16);
}

export function randomUuid(): string {
  return crypto.randomUUID();
}
