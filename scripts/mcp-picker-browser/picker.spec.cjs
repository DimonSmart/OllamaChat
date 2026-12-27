const { test, expect } = require('@playwright/test');
const fs = require('node:fs');
const path = require('node:path');

const baseUrl = process.env.MCP_PICKER_BASE_URL || 'http://127.0.0.1:5080';
const fixtureRoot = process.env.OLLAMACHAT_STORAGE_ROOT;
const discoveryLog = path.join(fixtureRoot, 'discovery.log');
const panel = page => page.locator('.mcp-bindings-picker__popover:visible');
const row = (page, name) => panel(page).locator('.mcp-bindings-picker__entry')
  .filter({ has: page.getByText(name, { exact: true }) });
const status = row => row.locator('.mcp-bindings-picker__state');
const toggle = row => row.locator('.mcp-bindings-picker__row .mud-checkbox').first();
const tool = (row, name) => row.locator('.mcp-tool-row').filter({ hasText: name });
const entries = page => panel(page).locator('.mcp-bindings-picker__entry');
const dialog = page => page.locator('.mud-dialog:visible');
const connectionDialog = page => dialog(page).filter({ has: page.getByText(/^Connection settings/) });

async function openPicker(page) {
  await expect(dialog(page)).toBeVisible();
  const picker = dialog(page).getByRole('button', { name: 'Configure MCP servers' });
  if (!(await picker.isVisible())) await dialog(page).getByText('Tools', { exact: true }).click();
  await picker.click();
  await expect(panel(page)).toBeVisible();
}

async function startTemplate(page) {
  await page.goto(baseUrl + '/agent-templates');
  await page.getByRole('button', { name: 'Add Agent Template' }).click();
  await expect(dialog(page)).toBeVisible();
  await dialog(page).getByLabel('Agent Name').fill('MCP picker smoke template');
  await dialog(page).getByLabel('Instructions').fill('Test agent for MCP bindings verification.');
  await openPicker(page);
}

async function expand(row, name) {
  await row.getByRole('button', { name: 'Tools for ' + name }).click();
}

test('flat MCP picker with stable bounds, 20 servers, 50 tools, separate connection settings and responsive themes', async ({ page }, testInfo) => {
  test.setTimeout(150_000);
  await page.setViewportSize({ width: 1440, height: 900 });
  const errors = [];
  page.on('pageerror', error => errors.push(error.message));
  await startTemplate(page);
  await expect.poll(() => entries(page).count()).toBeGreaterThanOrEqual(20);
  expect(fs.existsSync(discoveryLog) ? fs.readFileSync(discoveryLog, 'utf8') : '').toBe('');

  const first = row(page, 'Demo MCP 01');
  const second = row(page, 'Demo MCP 02');
  await expect(status(first)).toHaveText('Choose tools');
  await toggle(first).click();
  await expect(status(first)).toHaveText('All tools');
  expect(fs.existsSync(discoveryLog) ? fs.readFileSync(discoveryLog, 'utf8') : '').toBe('');
  const before = await panel(page).boundingBox();
  const searchBounds = await panel(page).getByRole('textbox', { name: 'Search servers and tools' }).boundingBox();
  const filterBounds = await panel(page).locator('.mcp-bindings-picker__filters').boundingBox();
  expect(filterBounds.y - searchBounds.y - searchBounds.height).toBeLessThan(32);
  await expand(first, 'Demo MCP 01');
  await expect(first.locator('.mcp-tool-row')).toHaveCount(50);
  await expect(status(first)).toHaveText('All tools');
  await expand(second, 'Demo MCP 02');
  await expect(second.locator('.mcp-tool-row')).toHaveCount(3);
  await expect(first.locator('.mcp-tool-row')).toHaveCount(50);
  const after = await panel(page).boundingBox();
  expect(Math.abs(after.y - before.y)).toBeLessThanOrEqual(2);
  expect(Math.abs(after.height - before.height)).toBeLessThanOrEqual(2);
  expect(fs.readFileSync(discoveryLog, 'utf8').trim().split('\n').sort()).toEqual(['initialize 1', 'initialize 2']);

  await tool(first, 'tool_01').locator('.mud-checkbox').click();
  await expect(status(first)).toHaveText('49 selected');
  await panel(page).screenshot({ path: testInfo.outputPath('dark-expanded.png') });
  await tool(first, 'tool_01').locator('.mud-checkbox').click();
  await expect(status(first)).toHaveText('50 selected');
  await toggle(first).click();
  await expect(status(first)).toHaveText('Choose tools');
  await toggle(first).click();
  await expect(status(first)).toHaveText('50 selected');
  await first.getByRole('button', { name: 'Allow all tools (including future tools)' }).click();
  await expect(status(first)).toHaveText('All tools');
  await expect(first).toContainText('All current and future tools are enabled.');
  await toggle(first).click();
  await expect(status(first)).toHaveText('Choose tools');
  await tool(first, 'tool_01').locator('.mud-checkbox').click();
  await expect(status(first)).toHaveText('1 selected');

  const search = panel(page).getByRole('textbox', { name: 'Search servers and tools' });
  await search.fill('Demo tool description 01/50');
  await expect(entries(page)).toHaveCount(1);
  await expect(first.locator('.mcp-tool-row')).toHaveCount(1);
  await search.fill('');
  await panel(page).getByRole('button', { name: 'Enabled only' }).click();
  await expect(entries(page)).toHaveCount(1);
  await tool(first, 'tool_01').locator('.mud-checkbox').click();
  await expect(entries(page)).toHaveCount(0);
  await panel(page).getByRole('button', { name: 'All servers' }).click();

  await search.fill('Demo MCP 03');
  const third = row(page, 'Demo MCP 03');
  await toggle(third).click();
  await expect(connectionDialog(page)).toBeVisible();
  await expect(panel(page)).not.toBeVisible();
  await expect(connectionDialog(page)).toContainText('Required override: Document');
  const document = connectionDialog(page).getByLabel('Document *', { exact: true });
  await document.fill('demo.md');
  await document.press('Tab');
  await expect(connectionDialog(page)).not.toContainText('Required override: Document');
  await connectionDialog(page).getByRole('button', { name: 'Add another connection' }).click();
  await connectionDialog(page).getByLabel('Display name (optional)', { exact: true }).fill('Another document');
  await connectionDialog(page).getByLabel('Display name (optional)', { exact: true }).press('Tab');
  await expect(connectionDialog(page)).toContainText('Another document');
  await connectionDialog(page).getByRole('button', { name: 'Done' }).click();
  await expect(connectionDialog(page)).not.toBeVisible();
  await expect(panel(page)).toBeVisible();
  await expect(entries(page)).toHaveCount(2);
  const added = entries(page).filter({ hasText: 'Another document' });
  await added.getByRole('button', { name: /Settings for/ }).click();
  await connectionDialog(page).getByRole('button', { name: 'Remove connection' }).click();
  await expect(connectionDialog(page)).not.toBeVisible();
  await expect(entries(page)).toHaveCount(1);

  await search.fill('Demo MCP 20');
  const failing = row(page, 'Demo MCP 20');
  await expand(failing, 'Demo MCP 20');
  await expect(failing).toContainText('Tool discovery failed.');
  await failing.getByRole('button', { name: 'Retry' }).click();
  await expect(failing).toContainText('Tool discovery failed.');
  await search.fill('');
  await expect.poll(() => entries(page).count()).toBeGreaterThanOrEqual(20);
  await page.screenshot({ path: testInfo.outputPath('dark-desktop.png') });

  await panel(page).getByRole('button', { name: 'Done' }).click();
  await expect(panel(page)).not.toBeVisible();
  const dynamicTools = dialog(page).getByRole('checkbox', { name: 'Select MCP tools dynamically' });
  await expect(dynamicTools).not.toBeChecked();
  await dynamicTools.check();
  await dialog(page).getByRole('button', { name: 'Save', exact: true }).click();
  await expect(dialog(page)).not.toBeVisible();
  await page.getByRole('textbox', { name: 'Search agent templates...' }).fill('MCP picker smoke template');
  const saved = page.locator('[data-agent-name="MCP picker smoke template"]');
  await expect(page.locator('.agent-hierarchy-list .agent-hierarchy-row')).toHaveCount(1);
  await expect(saved).toBeVisible();
  await saved.getByRole('button', { name: 'Edit template' }).click();
  await expect(dialog(page).getByLabel('Agent Name')).toHaveValue('MCP picker smoke template');
  await openPicker(page);
  await expect(dialog(page).getByRole('checkbox', { name: 'Select MCP tools dynamically' })).toBeChecked();
  await panel(page).getByRole('textbox', { name: 'Search servers and tools' }).fill('Demo MCP 03');
  await expect(status(row(page, 'Demo MCP 03'))).toHaveText('All tools');
  await row(page, 'Demo MCP 03').getByRole('button', { name: 'Settings for Demo MCP 03' }).click();
  await expect(connectionDialog(page).getByLabel('Document *', { exact: true })).toHaveValue('demo.md');
  await connectionDialog(page).getByRole('button', { name: 'Done' }).click();
  await expect(panel(page)).toBeVisible();
  await panel(page).getByRole('button', { name: 'Done' }).click();
  await dialog(page).getByRole('button', { name: 'Cancel', exact: true }).click();
  await expect(dialog(page)).not.toBeVisible();
  await page.getByRole('button', { name: 'Toggle light and dark theme' }).click();
  await page.setViewportSize({ width: 420, height: 800 });
  await page.getByRole('button', { name: 'Add Agent Template' }).click();
  await openPicker(page);
  await expect.poll(() => entries(page).count()).toBeGreaterThanOrEqual(20);
  const list = panel(page).locator('.mcp-bindings-picker__rows');
  const metrics = await list.evaluate(el => ({
    height: el.clientHeight, scrollHeight: el.scrollHeight,
    width: el.clientWidth, scrollWidth: el.scrollWidth
  }));
  expect(metrics.scrollHeight).toBeGreaterThan(metrics.height);
  expect(metrics.scrollWidth).toBeLessThanOrEqual(metrics.width + 2);
  await expect(panel(page).getByText('Manage MCP Servers', { exact: true })).toBeVisible();
  await panel(page).screenshot({ path: testInfo.outputPath('light-narrow.png') });
  await page.keyboard.press('Escape');
  await expect(panel(page)).not.toBeVisible();
  expect(errors).toEqual([]);
});


test('hierarchical agent management and background selection', async ({ page }) => {
  await page.goto(baseUrl + '/agent-templates');
  const search = page.getByRole('textbox', { name: 'Search agent templates...' });
  const worker = page.locator('[data-agent-name="Demos/Factory/Worker"]');
  await expect(page.getByRole('button', { name: /Demos/ })).toBeVisible();
  await expect(worker).toHaveCount(0);
  await page.getByRole('button', { name: /^Demos/ }).click();
  await page.getByRole('button', { name: /^Factory/ }).click();
  await expect(worker).toBeVisible();
  await search.fill('demos/factory/worker');
  await expect(worker).toBeVisible();
  await expect(page.locator('[data-agent-name="Default Assistant"]')).toHaveCount(0);
  await search.fill('');
  await page.getByRole('button', { name: 'Add Agent Template' }).click();
  await dialog(page).getByLabel('Agent Name').fill('Browser Test / Nested / Test agent');
  await dialog(page).getByLabel('Instructions').fill('Test agent.');
  await dialog(page).getByLabel('Summary').fill('Unique hierarchical test summary');
  await dialog(page).getByText('Background Agents', { exact: true }).click();
  await dialog(page).getByRole('button', { name: 'Add Background Agent' }).click();
  await dialog(page).getByLabel('Search agents').fill('Demos/Factory/Worker');
  await dialog(page).locator('[data-agent-name="Demos/Factory/Worker"]').getByRole('button').click();
  await expect(dialog(page).getByText('Demos/Factory/Worker', { exact: true })).toBeVisible();
  await dialog(page).getByRole('button', { name: 'Save', exact: true }).click();
  await expect(dialog(page)).not.toBeVisible();
  await search.fill('unique hierarchical test summary');
  const created = page.locator('[data-agent-name="Browser Test/Nested/Test agent"]');
  await expect(created).toBeVisible();
  await created.getByRole('button', { name: 'Edit template' }).click();
  await dialog(page).getByLabel('Agent Name').fill('Other/Test agent');
  await dialog(page).getByRole('button', { name: 'Save', exact: true }).click();
  await expect(dialog(page)).not.toBeVisible();
  await expect(created).toHaveCount(0);
  await expect(page.locator('[data-agent-name="Other/Test agent"]')).toBeVisible();
});
