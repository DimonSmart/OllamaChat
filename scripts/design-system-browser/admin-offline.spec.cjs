const { test, expect } = require('@playwright/test');
const fs = require('node:fs');
const path = require('node:path');
const base = process.env.MCP_PICKER_BASE_URL || 'http://127.0.0.1:5080';
const output = path.resolve(process.env.VISUAL_EVIDENCE_DIR || 'visual-evidence', 'offline');

test.use({ viewport: { width: 1280, height: 800 }, colorScheme: 'dark', actionTimeout: 15000 });
test('administrative settings and MCP CRUD remain available without a reachable or configured LLM', async ({ page }) => {
  test.setTimeout(120000);
  fs.mkdirSync(output, { recursive: true });
  const errors = [];
  page.on('pageerror', e => errors.push(e.message));
  const modal = page.locator('.mud-dialog:visible');
  async function checkSettings() {
    await page.goto(base + '/app-settings');
    const save = page.getByRole('button', { name: 'Save application settings' });
    await expect(save).toBeVisible({ timeout: 30000 });
    await expect(page).toHaveURL(/\/app-settings$/);
    await page.getByLabel('User name', { exact: true }).fill('Offline administrator');
    await save.click();
    await expect(page.getByText('Application settings saved successfully', { exact: true })).toBeVisible();
    await page.reload();
    await expect(page.getByLabel('User name', { exact: true })).toHaveValue('Offline administrator');
  }
  async function openMcp() {
    await page.goto(base + '/mcp-servers');
    await expect(page.getByRole('button', { name: 'Add Server', exact: true })).toBeVisible({ timeout: 30000 });
    await expect(page).toHaveURL(/\/mcp-servers$/);
  }
  await checkSettings();
  await expect(page.locator('[data-navigation-ready="true"]')).toBeAttached();
  await page.locator('#local-navigation a[href="/mcp-servers"]').click();
  await expect(page.getByRole('button', { name: 'Add Server', exact: true })).toBeVisible();
  await expect(page.locator('#local-navigation a[href="/mcp-servers"]')).toHaveAttribute('aria-current', 'page');
  await page.locator('#local-navigation a[href="/app-settings"]').click();
  await expect(page.getByRole('button', { name: 'Save application settings' })).toBeVisible();
  await page.screenshot({ path: path.join(output, 'settings-offline.png') });
  await openMcp();
  await page.screenshot({ path: path.join(output, 'mcp-offline.png') });
  await page.getByRole('button', { name: 'Add Server', exact: true }).click();
  await expect(modal).toBeVisible();
  await modal.getByLabel('Server Name', { exact: true }).fill('Offline test server');
  await modal.getByLabel('Command', { exact: true }).fill('offline-test-command');
  await modal.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(modal).not.toBeVisible();
  const search = page.locator('input[placeholder="Search servers..."]');
  await search.fill('Offline test server');
  const row = page.getByRole('row').filter({ hasText: 'Offline test server' });
  await expect(row).toBeVisible();
  await row.getByRole('button', { name: 'Delete server' }).click();
  await modal.getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(row).toHaveCount(0);
  // Remove the isolated fixture's registered LLM servers through the real UI.
  await page.goto(base + '/llm-servers');
  const remove = page.getByRole('button', { name: 'Delete server' });
  await expect(remove.first()).toBeVisible();
  while (await remove.count()) {
    const count = await remove.count();
    await remove.first().click();
    await modal.getByRole('button', { name: 'Delete', exact: true }).click();
    await expect(remove).toHaveCount(count - 1);
  }
  await expect(page.getByText('No LLM servers yet.', { exact: true })).toBeVisible();
  await page.screenshot({ path: path.join(output, 'llm-empty.png') });
  await openMcp();
  await checkSettings();
  await page.screenshot({ path: path.join(output, 'settings-no-llm.png') });
  expect(errors).toEqual([]);
});

test('Dreaming waits 15 minutes by default and saves an edited inactivity interval offline', async ({ page }) => {
  await page.goto(base + '/app-settings');
  const save = page.getByRole('button', { name: 'Save application settings' });
  const dreaming = page.getByText('Dreaming: archive completed discussions in the background', { exact: true });
  const minutes = page.getByLabel('Dreaming inactivity (minutes)', { exact: true });
  await expect(save).toBeVisible({ timeout: 30000 });
  await expect(minutes).toHaveValue('15');
  await expect(minutes).toBeDisabled();
  await dreaming.click();
  await expect(minutes).toBeEnabled();
  await minutes.fill('2');
  await save.click();
  await expect(page.getByText('Application settings saved successfully', { exact: true })).toBeVisible();
  await page.reload();
  await expect(minutes).toHaveValue('2');
  await expect(minutes).toBeEnabled();
  await minutes.fill('15');
  await dreaming.click();
  await expect(minutes).toBeDisabled();
  await save.click();
  await expect(page.getByText('Application settings saved successfully', { exact: true })).toBeVisible();
});
