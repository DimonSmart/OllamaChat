const { test, expect } = require('@playwright/test');

const base = process.env.MCP_PICKER_BASE_URL || 'http://127.0.0.1:5080';
const modal = page => page.locator('.mud-dialog:visible');
const picker = page => page.locator('.agent-hierarchy-picker-button').first();
const defaultAgentId = '8ded8ce4-944a-4db7-9da4-96fd3ab17638';

test.use({ viewport: { width: 1280, height: 800 }, actionTimeout: 15000 });

test('agent catalog launches the selected definition without starting execution, and retains restore', async ({ page }) => {
  test.setTimeout(120000);
  await page.goto(base + '/agent-templates');
  const search = page.getByPlaceholder('Search agent templates...');
  await expect(search).toBeVisible({ timeout: 30000 });
  await search.fill('Diogenes');
  const launch = page.getByRole('button', { name: 'Start chat with Philosophers/Diogenes', exact: true });
  await expect(launch).toBeVisible();

  await expect(page.getByText('Restore Built-ins', { exact: true })).not.toBeVisible();
  await page.getByRole('button', { name: 'Agent template actions', exact: true }).click();
  await page.getByText('Restore Built-ins', { exact: true }).click();
  await expect(modal(page).getByText('Restore Built-in Agent Templates')).toBeVisible();
  await modal(page).getByRole('button', { name: 'Cancel' }).click();
  await expect(modal(page)).not.toBeVisible();

  await launch.click();
  await expect(page).toHaveURL(/\/chat(?:\?.*)?$/);
  await expect(picker(page)).toContainText('Philosophers/Diogenes', { timeout: 30000 });
  await expect(page.locator('.chat-workspace')).not.toBeVisible();
});

test('workflow catalog hides implementation metadata and opens the launch form', async ({ page }) => {
  test.setTimeout(120000);
  await page.goto(base + '/workflow-definitions');
  const workflow = 'Philosopher Battle Group Chat';
  const launch = page.getByRole('button', { name: 'Prepare workflow ' + workflow, exact: true });
  await expect(launch).toBeVisible({ timeout: 30000 });
  for (const column of ['Workflow Id', 'Created', 'Updated', 'Source']) {
    await expect(page.getByRole('columnheader', { name: column, exact: true })).toHaveCount(0);
  }
  await expect(page.getByText('Restore Built-ins', { exact: true })).not.toBeVisible();
  await page.getByRole('button', { name: 'Workflow actions', exact: true }).click();
  await page.getByText('Restore Built-ins', { exact: true }).click();
  await expect(modal(page).getByText('Restore Built-in Workflows')).toBeVisible();
  await modal(page).getByRole('button', { name: 'Cancel' }).click();

  await launch.click();
  await expect(page).toHaveURL(/\/chat(?:\?.*)?$/);
  await expect(picker(page)).toContainText(workflow, { timeout: 30000 });
  await expect(page.locator('.chat-workspace')).not.toBeVisible();
});

test('contextual link opens the exact saved agent editor and is consumed on dismissal', async ({ page }) => {
  await page.goto(base + '/agent-templates?edit=' + defaultAgentId);
  await expect(modal(page)).toBeVisible({ timeout: 30000 });
  await expect(modal(page).getByLabel('Agent Name')).toHaveValue('Default Assistant');
  await modal(page).getByRole('button', { name: 'Cancel', exact: true }).click();
  await expect(modal(page)).not.toBeVisible();
  await expect(page).toHaveURL(/\/agent-templates$/);
  await page.reload();
  await expect(page.getByRole('button', { name: 'Add Agent Template' })).toBeVisible({ timeout: 30000 });
  await expect(modal(page)).not.toBeVisible();
});
