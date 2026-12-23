const { test, expect } = require('@playwright/test');
const base = process.env.MCP_PICKER_BASE_URL || 'http://127.0.0.1:5080';

test.use({ viewport: { width: 1280, height: 800 }, colorScheme: 'dark', actionTimeout: 15000 });

test('all seven capability profiles are reachable from one overview', async ({ page }) => {
  const links = [
    ['Task planning', '/todo-provider-profiles'],
    ['Agent modes', '/agent-mode-provider-profiles'],
    ['File access', '/file-access-provider-profiles'],
    ['Sandboxed execution', '/sandbox-profiles'],
    ['Skills', '/agent-skills-profiles'],
    ['Knowledge retrieval (RAG)', '/rag-provider-profiles'],
    ['Context management', '/compaction-profiles']
  ];
  for (const [label, route] of links) {
    await page.goto(base + '/agent-capabilities');
    const pageContent = page.locator('.app-page');
    await expect(pageContent.getByText('Agent Capabilities', { exact: true })).toBeVisible();
    const link = pageContent.getByRole('link', { name: label, exact: true });
    await expect(link).toHaveAttribute('href', route);
    await link.click();
    await expect(page).toHaveURL(base + route);
    await expect(page.locator('.app-page')).toBeVisible();
    await expect(page.getByText('Page not found', { exact: true })).toHaveCount(0);
  }
});

test('theme switch moved into settings and reserved title fields are hidden', async ({ page }) => {
  await page.goto(base + '/app-settings');
  await expect(page.getByRole('button', { name: 'Save application settings' })).toBeVisible();
  const theme = page.getByText('Dark theme', { exact: true });
  const color = () => page.evaluate(() => getComputedStyle(document.documentElement).getPropertyValue('--mud-palette-surface').trim());
  const original = await color();
  await theme.click();
  await expect.poll(color).not.toBe(original);
  await page.getByRole('button', { name: 'Toggle light and dark theme' }).click();
  await expect.poll(color).toBe(original);
  await expect(page.getByText('Automatic title model', { exact: true })).toHaveCount(0);
  await expect(page.getByLabel('Automatic title prompt', { exact: true })).toHaveCount(0);
  await page.goto(base + '/appearance');
  await expect(page.getByText('Application Settings', { exact: true }).last()).toBeVisible();
  await expect(page.getByRole('button', { name: 'Save application settings' })).toBeVisible();
});

test('scheduled tasks use consistent task terminology and compact list', async ({ page }) => {
  const name = `UX verification task ${Date.now()}`;
  await page.goto(base + '/scheduled-tasks');
  await expect(page.getByText('Scheduled times trigger notifications or deliver a message to a saved chat. An attached standalone agent runs only when you choose Run Now.')).toBeVisible();
  const add = page.getByRole('button', { name: 'Add Task', exact: true });
  await expect(add).toBeEnabled({ timeout: 30000 });
  await add.click();
  const modal = page.locator('.mud-dialog:visible');
  await expect(modal.getByText('Create Task', { exact: true })).toBeVisible({ timeout: 30000 });
  await modal.getByLabel('Name', { exact: true }).fill(name);
  // A disabled fixture does not fire notifications or start agents.
  await modal.getByText('Enabled', { exact: true }).click();
  await modal.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(modal).not.toBeVisible();
  const row = page.getByRole('row').filter({ hasText: name });
  await expect(row).toBeVisible();
  await expect(row.getByRole('button', { name: 'Run Now', exact: true })).toBeDisabled();
  await row.getByRole('button', { name: 'Edit task', exact: true }).click();
  await expect(modal.getByText('Edit Task', { exact: true })).toBeVisible();
  await modal.getByRole('button', { name: 'Cancel', exact: true }).click();
  await row.getByRole('button', { name: 'Delete task', exact: true }).click();
  await expect(modal.getByText('Delete Task', { exact: true })).toBeVisible();
  await modal.getByRole('button', { name: 'Delete', exact: true }).click();
  await expect(row).toHaveCount(0);
});
