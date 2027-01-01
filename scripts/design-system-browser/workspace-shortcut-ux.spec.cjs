const { test, expect } = require('@playwright/test');
const fs = require('node:fs');
const path = require('node:path');
const base = process.env.MCP_PICKER_BASE_URL || 'http://127.0.0.1:5080';
const storage = process.env.OLLAMACHAT_STORAGE_ROOT;

test.use({ viewport: { width: 1440, height: 900 }, actionTimeout: 15000 });

test('workspace shortcuts target the actual ToDot root and topic, including saved history', async ({ page, context }, testInfo) => {
  test.skip(process.env.VISUAL_REVISION !== 'after' || !storage, 'Requires the isolated after-revision visual fixture.');
  test.setTimeout(150000);
  await context.grantPermissions(['clipboard-read', 'clipboard-write'], { origin: new URL(base).origin });
  const sidebar = page.locator('.open-chat-list');
  const menu = page.locator('.open-chat-context-menu:visible');
  const row = (title, state = 'live') => sidebar.locator('.open-chat-' + state)
    .filter({ has: page.getByRole('button', { name: title, exact: true }) });
  const showMenu = async (target, title) => {
    await target.getByRole('button', { name: 'Actions for ' + title, exact: true }).click();
    await expect(menu).toBeVisible();
  };
  const copiedPath = async () => page.evaluate(() => navigator.clipboard.readText());
  const copy = async (target, title, expected) => {
    await showMenu(target, title);
    await menu.getByText('Copy workspace path', { exact: true }).click();
    await expect.poll(copiedPath).toBe(expected);
    await expect(menu).not.toBeVisible();
  };
  const close = async (target, title) => {
    await showMenu(target, title);
    await menu.getByText('Close chat', { exact: true }).click();
    await expect(target).toHaveCount(0, { timeout: 30000 });
  };
  const docs = () => fs.readdirSync(path.join(storage, 'Chats'))
    .filter(name => name.endsWith('.json'))
    .map(name => JSON.parse(fs.readFileSync(path.join(storage, 'Chats', name), 'utf8')));
  const start = Date.now();

  await page.goto(base + '/chat?agent=6df70f81-8b09-44c8-8ee8-dca525353c11');
  const allow = page.getByRole('button', { name: 'Allow topic agent', exact: true });
  await expect(allow).toBeVisible({ timeout: 30000 });
  await allow.click();
  await page.getByRole('textbox', { name: 'Search agents' }).fill('README Writer');
  await page.locator('button[title="Programming/README Writer"]').click();
  await expect(page.getByText('Programming/README Writer', { exact: true })).toBeVisible();

  const rootTitle = 'ToDot', topicTitle = 'Workspace shortcut fixture', noWorkspaceTitle = 'No workspace shortcut fixture';
  const input = page.locator('.chat-composer textarea');
  const send = page.getByRole('button', { name: 'Send message', exact: true });
  await input.fill('Route the workspace shortcut fixture.');
  await expect(send).toBeEnabled({ timeout: 30000 });
  await send.click();
  await expect(page.getByRole('button', { name: 'From ' + topicTitle, exact: true })).toBeVisible({ timeout: 60000 });
  const rootRow = row(rootTitle);
  const topicRow = row(topicTitle);
  await expect(rootRow.getByRole('img', { name: 'Idle', exact: true })).toBeVisible({ timeout: 30000 });
  await expect(topicRow).toBeVisible();
  const topicDocument = docs().find(d => d.parentChatId && d.title === topicTitle && Date.parse(d.createdAtUtc) >= start - 1000);
  expect(topicDocument).toBeTruthy();
  const rootDocument = docs().find(d => d.id === topicDocument.parentChatId);
  expect(rootDocument).toBeTruthy();
  const rootPath = rootDocument.launch.overrides.workspacePath;
  const topicPath = topicDocument.launch.overrides.workspacePath;
  expect(rootPath).toBe(path.join(storage, 'Workspaces', 'todot-root-' + rootDocument.id.replaceAll('-', '')));
  expect(path.dirname(topicPath)).toBe(rootPath);
  expect(topicPath).not.toBe(rootPath);
  expect(fs.statSync(rootPath).isDirectory()).toBe(true);
  expect(fs.statSync(topicPath).isDirectory()).toBe(true);

  await copy(rootRow, rootTitle, rootPath);
  await copy(topicRow, topicTitle, topicPath);
  await expect(rootRow.locator('.open-chat-select')).toHaveAttribute('aria-current', 'true');
  await expect(topicRow.locator('.open-chat-select')).toHaveAttribute('aria-current', 'false');

  // A chat without filesystem workspace offers neither action.
  await input.fill('Route the no-workspace shortcut fixture.');
  await expect(send).toBeEnabled({ timeout: 30000 });
  await send.click();
  await expect(page.getByRole('button', { name: 'From ' + noWorkspaceTitle, exact: true })).toBeVisible({ timeout: 60000 });
  await expect(rootRow.getByRole('img', { name: 'Idle', exact: true })).toBeVisible({ timeout: 30000 });
  const noWorkspace = row(noWorkspaceTitle);
  await showMenu(noWorkspace, noWorkspaceTitle);
  await expect(menu.getByText('Copy workspace path', { exact: true })).toHaveCount(0);
  await expect(menu.getByText('Open workspace folder on host', { exact: true })).toHaveCount(0);
  await page.keyboard.press('Escape');
  await expect(menu).not.toBeVisible();

  // Clipboard denial provides the exact path in a selectable read-only field.
  await page.evaluate(() => { window.savedCopyText = window.copyText; window.copyText = () => Promise.reject(new Error('Clipboard denied')); });
  await showMenu(topicRow, topicTitle);
  await menu.getByText('Copy workspace path', { exact: true }).click();
  const manual = page.locator('.mud-dialog:visible');
  await expect(manual.getByRole('textbox', { name: 'Workspace path', exact: true })).toHaveValue(topicPath);
  await manual.locator('.mud-dialog-actions').getByRole('button', { name: 'Close', exact: true }).click();
  await expect(manual).not.toBeVisible();
  await page.evaluate(() => { window.copyText = window.savedCopyText; delete window.savedCopyText; });

  await close(topicRow, topicTitle);
  const savedTopic = row(topicTitle, 'saved');
  await expect(savedTopic).toBeVisible();
  await copy(savedTopic, topicTitle, topicPath);
  await expect(rootRow.locator('.open-chat-select')).toHaveAttribute('aria-current', 'true');
  await close(noWorkspace, noWorkspaceTitle);
  await close(rootRow, rootTitle);
  // Other visual tests can leave saved ToDots with the same title. Find this
  // project's root from its still-visible descendant, keyed by tree order.
  await sidebar.getByPlaceholder('Search chats').fill(topicTitle);
  const filteredSavedRoot = row(rootTitle, 'saved');
  await expect(filteredSavedRoot).toHaveCount(1);
  await copy(filteredSavedRoot, rootTitle, rootPath);
  await showMenu(savedTopic, topicTitle);
  await expect(menu.getByText('Copy workspace path', { exact: true })).toBeVisible();
  if (!process.env.DISPLAY && !process.env.WAYLAND_DISPLAY)
    await expect(menu.getByText('Open workspace folder on host', { exact: true })).toHaveCount(0);
  await page.screenshot({ path: testInfo.outputPath('workspace-shortcut-menu.png') });
});
