import { expect, test } from '@playwright/test';
import { mkdir, readFile } from 'node:fs/promises';
import { join } from 'node:path';

test('organizer compares synthetic capacity scenarios and exports the trial data', async ({ page }) => {
  await page.goto('/');
  await page.getByRole('button', { name: 'Open demo', exact: true }).click();
  await page.getByRole('link', { name: 'Capacity planning' }).click();
  await expect(page.getByRole('heading', { name: 'Capacity planning' })).toBeVisible();
  const reference = page.getByRole('group', { name: 'Scenario 1', exact: true });
  await expect(reference.getByLabel('Staff', { exact: true })).toHaveValue('12');
  await page.getByRole('button', { name: 'Run comparison' }).click();
  await expect(page.getByRole('heading', { name: 'Staffing results' })).toBeVisible({ timeout: 20_000 });
  await expect(page.getByRole('region', { name: 'All scenario results' }).getByRole('row')).toHaveCount(13);
  await page.getByRole('combobox', { name: 'Scenario', exact: true }).selectOption('Demand surge');
  const downloadReady = page.waitForEvent('download');
  await page.getByRole('button', { name: 'Export trial CSV' }).click();
  const download = await downloadReady;
  expect(download.suggestedFilename()).toBe('capacity-1729.csv');
  const csv = await readFile((await download.path())!, 'utf-8');
  expect(csv).toContain('demandPositions,filledPositions');
  expect(csv.trim().split('\r\n')).toHaveLength(145);

  const screenshots = process.env['SHIFT_SCHEDULER_SCREENSHOTS'];
  if (screenshots) {
    await mkdir(screenshots, { recursive: true });
    await page.screenshot({ path: join(screenshots, 'capacity.png'), fullPage: true });
  }

  await reference.getByLabel('Availability (%)', { exact: true }).fill('0');
  await expect(page.getByText('Inputs changed.', { exact: false })).toBeVisible();
  await page.getByRole('button', { name: 'Remove Demand surge' }).click();
  await page.getByRole('button', { name: 'Remove Lower availability' }).click();
  await page.getByRole('button', { name: 'Remove Two more staff' }).click();
  await page.getByText('Simulation and pay settings', { exact: true }).click();
  await page.getByLabel('Trials per scenario').fill('2');
  await page.getByRole('button', { name: 'Run comparison' }).click();
  await expect(page.getByText('0.0% filled', { exact: true })).toHaveCount(3);
  await page.setViewportSize({ width: 390, height: 844 });
  expect(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth)).toBe(true);
  await page.getByRole('link', { name: 'Back to schedule' }).click();
  await expect(page.getByRole('heading', { name: 'Pantry volunteer week' })).toBeVisible();
});
