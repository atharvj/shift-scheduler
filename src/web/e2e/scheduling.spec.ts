import { expect, test, type Page } from '@playwright/test';
import { mkdir } from 'node:fs/promises';
import { join } from 'node:path';
import { randomUUID } from 'node:crypto';

const password = `test-${randomUUID()}`;
const shiftStart = '2030-02-11T09:00';
const shiftEnd = '2030-02-11T10:00';
const availabilityStart = '2030-02-11T08:00';
const availabilityEnd = '2030-02-11T11:00';
const window = { start: '2030-02-11T08:00:00-06:00', end: '2030-02-11T11:00:00-06:00' };

async function register(page: Page, prefix: string) {
  await page.getByRole('button', { name: 'Create an account' }).click();
  await page.getByLabel('Username').fill(`${prefix}-${randomUUID().slice(0, 8)}`);
  await page.getByLabel('Password', { exact: true }).fill(password);
  await page.getByRole('button', { name: 'Create account', exact: true }).click();
}

async function signUp(page: Page, prefix = 'organizer') {
  await page.goto('/signin');
  await register(page, prefix);
  await expect(page.getByRole('heading', { name: 'Workspaces', exact: true })).toBeVisible();
}

async function write(page: Page, method: 'POST' | 'PUT', url: string, data: unknown, revision?: string) {
  const csrf = await page.request.get('/api/auth/csrf');
  expect(csrf.ok()).toBeTruthy();
  const headers: Record<string, string> = { 'X-XSRF-TOKEN': (await csrf.json()).token };
  if (revision) headers['If-Match'] = revision;
  return page.request.fetch(url, { method, data, headers });
}

async function seed(page: Page, headcount: number) {
  const org = await write(page, 'POST', '/api/organizations', { name: 'Synthetic coverage team' });
  expect(org.status()).toBe(201);
  const organization = await org.json();
  const root = `/api/organizations/${organization.id}`;
  const member = await write(page, 'POST', `${root}/members`, { name: 'Morgan Example', roles: ['check-in'] });
  expect(member.status()).toBe(201);
  const person = await member.json();
  const created = await write(page, 'POST', `${root}/periods`, { name: 'Synthetic schedule' });
  expect(created.status()).toBe(201);
  const period = await created.json();
  const path = `${root}/periods/${period.id}`;
  const shift = await write(page, 'POST', `${path}/shifts`, {
    name: 'Intake desk', start: '2030-02-11T09:00:00-06:00', end: '2030-02-11T10:00:00-06:00',
    requirements: [{ role: 'check-in', count: headcount }],
  }, created.headers()['etag']);
  expect(shift.status()).toBe(201);
  const availabilityPath = `${path}/members/${person.id}/availability`;
  const available = await write(page, 'PUT', availabilityPath, { windows: [window] }, shift.headers()['etag']);
  expect(available.status()).toBe(200);
  return { orgId: organization.id as string, path, availabilityPath, revision: available.headers()['etag'] };
}

test('organizer plans and publishes a schedule after an invited member submits mobile availability', async ({ page, browser, baseURL }) => {
  await signUp(page);
  await page.getByLabel('Organization name').fill('Riverbend crew');
  await page.getByRole('button', { name: 'Create organization' }).click();
  await page.getByLabel('Period name').fill('Community open house');
  await page.getByRole('button', { name: 'Create period' }).click();
  await page.getByRole('button', { name: 'Add shift', exact: true }).click();
  const shiftForm = page.getByRole('dialog', { name: 'Add a shift' });
  await shiftForm.getByLabel('Shift name').fill('Front desk');
  await page.getByLabel('Shift start').fill(shiftStart);
  await page.getByLabel('Shift end').fill(shiftEnd);
  await page.getByLabel('Required role').fill('check-in');
  await shiftForm.getByRole('button', { name: 'Add shift', exact: true }).click();
  await expect(page.getByText('Shift added.')).toBeVisible();

  await page.getByRole('button', { name: 'Members', exact: true }).click();
  await page.getByLabel('Member name').fill('Casey Example');
  await page.getByLabel('Qualifications').fill('check-in');
  await page.getByRole('button', { name: 'Add member' }).click();
  await page.getByRole('button', { name: 'Create invitation link' }).click();
  await expect(page.getByLabel('Invitation URL')).toHaveValue(/\/invite#/);
  const link = await page.getByLabel('Invitation URL').inputValue();

  const mobile = await browser.newContext({
    baseURL, viewport: { width: 390, height: 844 }, deviceScaleFactor: 1, hasTouch: true, isMobile: true, timezoneId: 'America/Chicago',
  });
  try {
    const member = await mobile.newPage();
    await member.goto(link);
    await register(member, 'volunteer');
    await member.getByRole('button', { name: 'Accept invitation' }).click();
    await expect(member.getByRole('heading', { name: 'My availability' })).toBeVisible();
    const available = member.getByRole('checkbox', { name: /Available for Front desk/ });
    await available.check();
    await available.uncheck();
    await available.check();
    await member.locator('summary').filter({ hasText: 'Custom hours' }).click();
    await member.getByRole('button', { name: 'Add time window' }).click();
    await expect(member.getByLabel('Start time')).toHaveCount(2);
    await member.getByLabel('Start time').last().fill(availabilityStart);
    await member.getByLabel('End time').last().fill(availabilityEnd);
    await member.locator('summary').filter({ hasText: 'Custom hours' }).click();
    await member.getByRole('combobox', { name: 'Preference for Front desk' }).selectOption({ label: 'Strongly prefer' });
    await member.getByRole('button', { name: 'Save availability' }).click();
    await expect(member.getByText('Availability saved.')).toBeVisible();
    await expect(member.getByText('Submitted', { exact: true })).toBeVisible();

    await page.getByRole('button', { name: 'Schedule', exact: true }).click();
    await page.getByRole('button', { name: 'Generate schedule' }).click();
    await expect(page.getByText('Optimal', { exact: true })).toBeVisible();
    await expect(page.getByRole('region', { name: 'Workload distribution' }).getByText('Casey Example')).toBeVisible();
    await page.getByRole('button', { name: 'Edit assignments' }).click();
    await page.getByRole('checkbox', { name: 'Lock Front desk · check-in' }).check();
    await page.getByRole('button', { name: 'Save draft revision' }).click();
    await expect(page.getByRole('region', { name: 'Draft review' }).getByText('Manual draft', { exact: true })).toBeVisible();
    await page.getByRole('button', { name: 'Publish schedule' }).click();
    await expect(page.getByText('Schedule published.', { exact: false })).toBeVisible();
    await member.reload();

    await expect(member.getByRole('heading', { name: 'My published shifts' })).toBeVisible();
    await expect(member.getByRole('button', { name: 'List', exact: true })).toHaveAttribute('aria-pressed', 'true');
    await expect(member.getByRole('button', { name: /Front desk/ })).toBeVisible();
    const personalCalendar = await member.getByRole('link', { name: 'Export my calendar' }).getAttribute('href');
    const download = await member.request.get(personalCalendar!);
    expect(download.headers()['content-type']).toContain('text/calendar');
    expect(await download.text()).toContain('SUMMARY:Front desk');
    const organizationCalendar = await page.getByRole('link', { name: 'Export organization calendar' }).getAttribute('href');
    expect((await member.request.get(organizationCalendar!)).status()).toBe(404);
    expect((await page.request.get(organizationCalendar!)).ok()).toBe(true);
    expect(await member.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  } finally {
    await mobile.close();
  }
});

test('infeasible staffing provides an actionable explanation and no publish action', async ({ page }) => {
  await signUp(page);
  const seeded = await seed(page, 2);
  await page.goto(`/organizations/${seeded.orgId}`);
  await page.getByRole('button', { name: 'Generate schedule' }).click();
  await expect(page.getByText('Infeasible', { exact: true })).toBeVisible();
  await expect(page.getByRole('list', { name: 'Scheduling explanations' }))
    .toContainText(/Intake desk.*Only 1 qualified person is available/i);
  await expect(page.getByRole('button', { name: 'Publish schedule' })).toHaveCount(0);
});

test('a concurrent edit prevents an organizer from publishing a stale draft', async ({ page }) => {
  await signUp(page);
  const seeded = await seed(page, 1);
  await page.goto(`/organizations/${seeded.orgId}`);
  await page.getByRole('button', { name: 'Generate schedule' }).click();
  await expect(page.getByRole('button', { name: 'Publish schedule' })).toBeEnabled();
  const changed = await write(page, 'PUT', seeded.availabilityPath, { windows: [window] }, seeded.revision);
  expect(changed.status()).toBe(200);
  await page.getByRole('button', { name: 'Publish schedule' }).click();
  await expect(page.getByRole('alert')).toContainText(/current period|inputs have changed/i);
  await expect(page.getByRole('button', { name: 'Publish schedule' })).toHaveCount(0);
  expect((await page.request.get(`${seeded.path}/published`)).status()).toBe(404);
});

test('anonymous and other signed-in accounts cannot access an organizer workspace', async ({ page, browser, baseURL }) => {
  await signUp(page, 'owner');
  const seeded = await seed(page, 1);
  const outside = await browser.newContext({ baseURL });
  try {
    const guest = await outside.newPage();
    await guest.goto(`/organizations/${seeded.orgId}`);
    await expect(guest.getByRole('heading', { name: 'Sign in' })).toBeVisible();
    expect((await guest.request.get(seeded.path)).status()).toBe(401);
    await register(guest, 'outsider');
    await expect(guest.getByRole('heading', { name: 'Workspaces', exact: true })).toBeVisible();
    expect((await guest.request.get(seeded.path)).status()).toBe(404);
    await guest.goto(`/organizations/${seeded.orgId}`);
    await expect(guest.getByRole('alert')).toBeVisible();
  } finally {
    await outside.close();
  }
});

test('synthetic demo opens a completed schedule in desktop calendar and mobile list', async ({ page }) => {
  await page.goto('/');
  await page.getByRole('button', { name: 'Open demo' }).click();
  await expect(page.getByRole('button', { name: 'Exit demo' })).toBeVisible();
  await expect(page.getByText('Synthetic demo')).toBeVisible();
  await page.getByRole('button', { name: 'Generate schedule' }).click();
  await expect(page.getByRole('button', { name: 'Publish schedule' })).toBeEnabled();
  await expect(page.getByRole('region', { name: 'Weekly calendar grid' })).toBeVisible();
  await page.getByRole('button', { name: /Morning intake/ }).first().click();
  await page.getByRole('button', { name: 'Edit people & locks' }).click();
  const editor = page.getByRole('region', { name: 'Edit this shift’s assignments' });
  await expect(editor.locator('fieldset')).toHaveCount(1);
  await editor.getByRole('checkbox', { name: /Lock Morning intake/ }).first().check();
  await page.getByRole('button', { name: 'Save draft revision' }).click();
  await expect(page.getByRole('region', { name: 'Draft review' }).getByText('Manual draft', { exact: true })).toBeVisible();
  await page.getByRole('button', { name: 'Publish schedule' }).click();
  await expect(page.getByText('This draft is published')).toBeVisible();
  await page.getByText('Revision history', { exact: true }).click();
  await page.getByRole('button', { name: /Review (Solver draft|Greedy fallback)/ }).click();
  await expect(page.getByText(/Viewing revision from/)).toBeVisible();
  await page.getByRole('button', { name: 'Back to current schedule' }).click();
  await page.getByText('Revision history', { exact: true }).click();
  const closeDetails = page.getByRole('button', { name: 'Close details' });
  if (await closeDetails.isVisible()) await closeDetails.click();
  const screenshotDirectory = process.env['SHIFT_SCHEDULER_SCREENSHOTS'];
  if (screenshotDirectory) {
    await mkdir(screenshotDirectory, { recursive: true });
    await page.screenshot({ path: join(screenshotDirectory, 'desktop.png'), fullPage: true });
  }

  await page.setViewportSize({ width: 390, height: 844 });
  await page.reload();
  await expect(page.getByRole('button', { name: 'List', exact: true })).toHaveAttribute('aria-pressed', 'true');
  await expect(page.getByRole('heading', { name: 'Weekly schedule' })).toBeVisible();
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  if (screenshotDirectory) {
    await page.getByRole('region', { name: 'Weekly schedule' }).evaluate(element => element.scrollIntoView({ block: 'start' }));
    await page.screenshot({ path: join(screenshotDirectory, 'mobile.png') });
  }
});


test('keyboard users can skip navigation and reach the page content', async ({ page }) => {
  await signUp(page, 'keyboard');
  await page.reload();
  const heading = page.getByRole('heading', { name: 'Workspaces', exact: true });
  await expect(heading).toBeVisible();
  await page.keyboard.press('Tab');
  await expect(page.getByRole('link', { name: 'Skip to content' })).toBeFocused();
  await page.keyboard.press('Enter');
  await expect(page.locator('main')).toBeFocused();
});

test('guest demos are isolated and cannot open a real workspace', async ({ page, browser }) => {
  await page.goto('/');
  await page.getByRole('button', { name: 'Open demo' }).click();
  await expect(page.getByText('Synthetic demo')).toBeVisible();
  const first = page.url();
  expect((await write(page, 'POST', '/api/organizations', { name: 'Real team' })).status()).toBe(403);

  const another = await browser.newPage({ baseURL: new URL(first).origin });
  try {
    await another.goto('/');
    await another.getByRole('button', { name: 'Open demo' }).click();
    await expect(another.getByText('Synthetic demo')).toBeVisible();
    expect(another.url()).not.toBe(first);
    expect((await another.request.get(new URL(first).pathname.replace('/organizations', '/api/organizations'))).status()).toBe(404);
  } finally { await another.close(); }
});

test('calendar edits show a working version while members retain the published shift', async ({ page }) => {
  await signUp(page);
  const seeded = await seed(page, 1);
  await page.goto(`/organizations/${seeded.orgId}`);
  await page.getByRole('button', { name: 'Generate schedule' }).click();
  await page.getByRole('button', { name: 'Publish schedule' }).click();
  await expect(page.getByText('This draft is published')).toBeVisible();

  await page.getByRole('button', { name: /Intake desk/ }).click();
  await page.getByRole('button', { name: 'Edit shift', exact: true }).click();
  const edit = page.getByRole('dialog', { name: 'Edit shift' });
  await edit.getByLabel('Shift name').fill('Welcome desk');
  await edit.getByRole('button', { name: 'Save shift changes' }).click();
  await expect(page.getByText('Unpublished changes', { exact: true })).toBeVisible();
  await expect(page.getByRole('button', { name: /Welcome desk.*1 open/ })).toBeVisible();
  await page.getByRole('button', { name: 'Published schedule', exact: true }).click();
  await expect(page.getByRole('button', { name: /Intake desk/ })).toBeVisible();
  await expect(page.getByRole('button', { name: /Welcome desk/ })).toHaveCount(0);
});
