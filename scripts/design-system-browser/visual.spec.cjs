const { test, expect } = require('@playwright/test');
const fs = require('node:fs');
const path = require('node:path');

const baseUrl = process.env.MCP_PICKER_BASE_URL || 'http://127.0.0.1:5080';
const output = path.resolve(process.env.VISUAL_EVIDENCE_DIR || 'visual-evidence');
const verify = process.env.VISUAL_REVISION !== 'before';
// Both revisions use the current UI contract. The revision flag controls
// additional assertions and evidence, not the age of the markup.
const launchButtonName = 'Start empty session';
const launchControl = page => page.getByRole('button', { name: 'More launch actions', exact: true });
async function startEmpty(page) {
  const button = launchControl(page);
  await expect(button).toBeEnabled({ timeout: 30000 });
  await button.click();
  await page.getByRole('menuitem', { name: launchButtonName, exact: true }).click();
}
const sizes = [[1920,1080], [1280,800], [768,1024], [390,844]];
const modelName = 'visual-model-with-a-long-technical-name-for-responsive-layout:latest';
test.use({ actionTimeout: 15000, navigationTimeout: 20000, colorScheme: 'dark' });
const themeButton = page => page.getByRole('button', { name: 'Toggle light and dark theme' });
const panel = page => page.locator('.mcp-bindings-picker__popover:visible');
const dialog = page => page.locator('.mud-dialog:visible');
const row = (page, name) => panel(page).locator('.mcp-bindings-picker__entry')
  .filter({ has: page.getByText(name, { exact: true }) });
const surface = page => page.evaluate(() => getComputedStyle(document.documentElement).getPropertyValue('--mud-palette-surface').trim());

// ChatManager and ChatSelection are application singletons, not browser-context
// state. Close sessions through the real UI and await removal before continuing.
async function showOpenChats(page) {
  await expect(page.locator('.multi-chat-layout[data-layout-ready="true"]')).toBeAttached({ timeout: 30000 });
  if (!(await page.locator('.open-chat-list').isVisible()))
    await page.getByRole('button', { name: 'Toggle open chats' }).click();
  await expect(page.locator('.open-chat-list')).toBeVisible();
}
async function dismissMobileChats(page) {
  if (page.viewportSize().width < 960 && await page.locator('.chat-navigation-scrim').isVisible())
    await page.locator('.chat-navigation-scrim').click({ position: { x: (await page.locator('.chat-navigation-scrim').boundingBox()).width - 5, y: 20 } });
}
async function closeAllChats(page) {
  await showOpenChats(page);
  const rows = page.locator('.open-chat-list .open-chat-live');
  const confirmClose = async dialog => {
    if (dialog.type() === 'confirm' && dialog.message().startsWith('Close this chat and stop its current work?')) {
      await dialog.accept();
    } else {
      await dialog.dismiss();
    }
  };
  page.on('dialog', confirmClose);
  try {
    let count = await rows.count();
    while (count > 0) {
      const actions = rows.first().getByRole('button', { name: /^Actions for / });
      if (await actions.count()) {
        await actions.click();
        await page.locator('.open-chat-context-menu:visible').getByText('Close chat', { exact: true }).click();
      } else {
        await rows.first().getByRole('button', { name: /^Close / }).click();
      }
      await expect(rows).toHaveCount(count - 1, { timeout: 30000 });
      count--;
    }
    await expect(rows).toHaveCount(0);
  } finally {
    page.off('dialog', confirmClose);
    await dismissMobileChats(page);
  }
}

async function open(page, route, ready, theme, width, height) {
  await page.setViewportSize({ width, height });
  await page.goto(baseUrl + route);
  const isChat = route === '/chat';
  await expect(isChat ? page.locator('.multi-chat-layout[data-layout-ready="true"]') : ready(page)).toBeVisible({ timeout: 30000 });
  await expect(themeButton(page)).toBeVisible();
  await expect.poll(() => surface(page)).not.toBe('');
  if (theme === 'light') {
    const dark = await surface(page);
    await themeButton(page).click();
    await expect.poll(() => surface(page)).not.toBe(dark);
  }
  if (isChat) await closeAllChats(page);
  await expect(ready(page)).toBeVisible({ timeout: 30000 });
}

// MudSelect renders both an outer and inner .mud-select element. Target the
// actual accessible trigger and its own list, including portaled options.
async function selectOption(page, trigger, optionText) {
  await expect(trigger).toBeVisible({ timeout: 30000 });
  await expect(trigger).toBeEnabled({ timeout: 30000 });
  if (await trigger.getAttribute('aria-expanded') !== 'true') await trigger.click();
  await expect(trigger).toHaveAttribute('aria-expanded', 'true');
  const listId = await trigger.getAttribute('aria-controls');
  expect(listId).toBeTruthy();
  const list = page.locator('[id="' + listId + '"]');
  await expect(list).toBeVisible();
  await list.getByText(optionText, { exact: true }).click();
  await expect(list).not.toBeVisible();
}

async function selectFixtureModel(page) {
  const picker = page.getByRole('button', { name: 'Select server and model' });
  const popover = page.locator('.server-model-picker__compact-popover:visible');
  if (!(await popover.isVisible())) await picker.click();
  await expect(popover).toBeVisible();
  await selectOption(page, popover.getByRole('combobox', { name: 'Model', exact: true }), modelName);
  // Selecting the already-selected model need not fire ValueChanged. Close
  // the containing menu through its own keyboard handler, not a stale option.
  await picker.press('Escape');
  await expect(picker).toHaveAttribute('aria-expanded', 'false');
  await expect(popover).not.toBeVisible();
}

async function capture(page, theme, width, height, name) {
  const folder = path.join(output, theme, width + 'x' + height);
  fs.mkdirSync(folder, { recursive: true });
  const metrics = await page.evaluate(() => {
    const root = document.documentElement;
    const toolbar = document.querySelector('.application-toolbar');
    const title = document.querySelector('.application-toolbar__title');
    const picker = [...document.querySelectorAll('.mcp-bindings-picker__popover')].find(e => e.getBoundingClientRect().width);
    const row = picker?.querySelector('.mcp-bindings-picker__row');
    const list = picker?.querySelector('.mcp-bindings-picker__rows');
    const bounds = e => { const r = e.getBoundingClientRect(); return { x:r.x, right:r.right, width:r.width, height:r.height }; };
    return {
      viewport: { width: innerWidth, height: innerHeight },
      documentWidth: root.scrollWidth,
      surface: getComputedStyle(root).getPropertyValue('--mud-palette-surface').trim(),
      controlGap: getComputedStyle(root).getPropertyValue('--app-control-gap').trim(),
      toolbarControls: [...document.querySelectorAll('.app-control-row :is(.mud-button-root,.mud-input.mud-input-outlined)')]
        .filter(c => c.getBoundingClientRect().width > 0 && (!c.matches('.mud-button-root') || !c.closest('.mud-input')))
        .map(c => ({ label: c.getAttribute('aria-label') || c.textContent.trim().slice(0, 40), height: c.getBoundingClientRect().height })),
      compactRow: getComputedStyle(root).getPropertyValue('--app-compact-row-height').trim(),
      toolbar: toolbar ? bounds(toolbar) : null,
      titleDisplay: title ? getComputedStyle(title).display : null,
      picker: picker ? bounds(picker) : null,
      rowDisplay: row ? getComputedStyle(row).display : null,
      rowMinHeight: row ? parseFloat(getComputedStyle(row).minHeight) : null,
      listOverflow: list ? list.scrollWidth - list.clientWidth : null,
      markdown: [...document.querySelectorAll('.chat-markdown-content pre')].map(e => ({
        width:e.clientWidth, scrollWidth:e.scrollWidth, overflowX:getComputedStyle(e).overflowX
      }))
    };
  });
  fs.writeFileSync(path.join(folder, name + '.json'), JSON.stringify(metrics, null, 2));
  await page.screenshot({ path: path.join(folder, name + '.png'), animations: 'disabled', caret: 'hide' });
  if (verify) {
    expect.soft(metrics.documentWidth, name + ' must not overflow the viewport').toBeLessThanOrEqual(width + 2);
    expect.soft(metrics.controlGap).not.toBe('');
    expect.soft(metrics.compactRow).not.toBe('');
    for (const control of metrics.toolbarControls)
      expect.soft(Math.abs(control.height - 40), name + ' toolbar: ' + control.label).toBeLessThanOrEqual(1);
    if (width <= 800 && metrics.titleDisplay) expect.soft(metrics.titleDisplay).toBe('none');
    if (metrics.picker) {
      expect.soft(metrics.picker.x).toBeGreaterThanOrEqual(-2);
      expect.soft(metrics.picker.right).toBeLessThanOrEqual(width + 2);
      expect.soft(metrics.rowDisplay).toBe('grid');
      expect.soft(metrics.rowMinHeight).toBeGreaterThanOrEqual(32);
      expect.soft(metrics.listOverflow).toBeLessThanOrEqual(2);
    }
    for (const pre of metrics.markdown) expect.soft(pre.overflowX).toBe('auto');
  }
}

async function checkPicker(page, theme, w, h, save) {
  const trigger = page.getByRole('button', { name: 'Configure MCP servers' }).last();
  await trigger.click();
  await expect(panel(page)).toBeVisible();
  await expect.poll(() => panel(page).locator('.mcp-bindings-picker__entry').count()).toBeGreaterThanOrEqual(21);
  const first = row(page, 'Demo MCP 01');
  await first.locator('.mud-checkbox').first().click();
  await first.getByRole('button', { name: 'Tools for Demo MCP 01' }).click();
  await expect(first.locator('.mcp-tool-row')).toHaveCount(50);
  await first.locator('.mcp-tool-row .mud-checkbox').first().click();
  await expect(first.locator('.mcp-bindings-picker__state')).toHaveText('49 selected');
  await save('mcp-expanded');
  const search = panel(page).getByRole('textbox', { name: 'Search servers and tools' });
  await search.fill('A very long MCP');
  await expect(panel(page).locator('.mcp-bindings-picker__entry')).toHaveCount(1);
  await save('mcp-long-name');
  await search.fill('Demo MCP 20');
  const error = row(page, 'Demo MCP 20');
  await error.getByRole('button', { name: 'Tools for Demo MCP 20' }).click();
  await expect(error).toContainText('Tool discovery failed.');
  await save('mcp-error');
  await search.focus();
  await page.keyboard.press('Tab');
  if (verify) {
    const focus = await panel(page).evaluate(el => {
      const active = document.activeElement;
      return { inside: el.contains(active), outline: getComputedStyle(active).outlineStyle,
        width: parseFloat(getComputedStyle(active).outlineWidth) };
    });
    expect.soft(focus.inside).toBe(true);
    expect.soft(focus.outline).not.toBe('none');
    expect.soft(focus.width).toBeGreaterThanOrEqual(2);
  }
  await page.keyboard.press('Escape');
  await expect(panel(page)).not.toBeVisible();
}

for (const [width, height] of sizes) for (const theme of ['dark','light']) {
  const suffix = theme + ' ' + width + 'x' + height;
  const screen = (name, route, ready, exercise) => test(name + ' ' + suffix, async ({ page }) => {
    test.setTimeout(90000);
    const errors = [];
    page.on('pageerror', error => errors.push(error.message));
    await open(page, route, ready, theme, width, height);
    const save = n => capture(page, theme, width, height, n);
    await save(name);
    if (exercise) await exercise(page, save);
    if (verify) expect.soft(errors).toEqual([]);
  });

  screen('chat-launch', '/chat', p => launchControl(p), async (p, save) => {
    const picker = p.getByRole('button', { name: 'Select server and model' });
    await picker.click();
    await expect(p.locator('.server-model-picker__compact-popover:visible')).toBeVisible();
    await save('model-picker');
    await selectFixtureModel(p);
    const start = launchControl(p);
    await expect(start).toBeEnabled();
    await save('chat-launch-ready');
    const composer = p.locator('.chat-composer textarea');
    await expect(composer).toBeVisible({ timeout: 30000 });
    await composer.fill('Show the deterministic Markdown sample.');
    await p.getByRole('button', { name: 'Send message', exact: true }).click();
    await expect(p.locator('.chat-workspace .chat-composer textarea')).toBeVisible({ timeout: 30000 });
    await expect(p.locator('.chat-markdown-content h1')).toHaveText('Design system sample', { timeout: 30000 });
    await save('active-chat');
    await expect(p.getByRole('button', { name: 'Send message', exact: true })).toBeVisible({ timeout: 30000 });
    await closeAllChats(p);
  });

  // Both revisions may already use the hierarchical list. Detect the actual
  // markup, not the before/after flag; older revisions can still use a grid.
  // Require the real Default Assistant entry before capturing either revision.
  screen('agent-templates', '/agent-templates', p => p.locator('[data-agent-name="Default Assistant"]')
    .or(p.getByRole('row').filter({ has: p.getByText('Default Assistant', { exact: true }) }))
    .first(), async (p, save) => {
    await p.getByRole('button', { name: 'Add Agent Template' }).click();
    await expect(dialog(p)).toBeVisible();
    await dialog(p).getByLabel('Agent Name').fill('Visual fixture agent with a long descriptive name');
    await dialog(p).getByLabel('Instructions').fill('Deterministic instructions for visual verification.');
    await save('agent-template-form');
    if (!(await dialog(p).getByRole('button', { name: 'Configure MCP servers' }).isVisible()))
      await dialog(p).getByText('Tools', { exact: true }).click();
    await checkPicker(p, theme, width, height, save);
  });

  for (const [name, route, label] of [['mcp-servers','/mcp-servers','Add Server'],
      ['llm-servers','/llm-servers','Add Server'], ['workflow-definitions','/workflow-definitions','Add Workflow']]) {
    screen(name, route, p => p.getByRole('button', { name: label, exact: true }), async (p, save) => {
      await p.getByRole('button', { name: label, exact: true }).click();
      await expect(dialog(p)).toBeVisible();
      await save(name + '-dialog');
    });
  }

  screen('admin-mcp-states', '/mcp-servers', p => p.getByRole('button', { name: 'Add Server', exact: true }), async (p, save) => {
    const search = p.locator('input[placeholder="Search servers..."]');
    await search.fill('no-fixture-server-matches-this-query');
    await expect(p.getByRole('row').filter({ hasText: 'Demo MCP 01' })).toHaveCount(0);
    await expect(p.getByText('No matching MCP servers.', { exact: true })).toBeVisible();
    await save('admin-mcp-no-results');
    await search.fill('Demo MCP 01');
    const fixtureRow = p.getByRole('row').filter({ hasText: 'Demo MCP 01' }).first();
    await expect(fixtureRow).toBeVisible();
    await fixtureRow.getByRole('button', { name: 'Edit server' }).click();
    await expect(dialog(p)).toBeVisible();
    await save('admin-mcp-edit');
    await dialog(p).getByRole('button', { name: 'Cancel' }).click();
    await expect(dialog(p)).not.toBeVisible();
    await fixtureRow.getByRole('button', { name: 'Delete server' }).click();
    await expect(dialog(p)).toBeVisible();
    await save('admin-mcp-delete');
    await dialog(p).getByRole('button', { name: 'Cancel' }).click();
    await expect(fixtureRow).toBeVisible();
    await p.getByRole('button', { name: 'Add Server', exact: true }).click();
    await expect(dialog(p)).toBeVisible();
    await dialog(p).getByRole('button', { name: 'Save', exact: true }).click();
    await expect(dialog(p)).toContainText(/Name is required|Required/i);
    await save('admin-mcp-validation');
    await dialog(p).getByRole('button', { name: 'Cancel' }).focus();
    await p.keyboard.press('Escape');
    await expect(dialog(p)).not.toBeVisible();
  });

  screen('mcp-playground', '/mcp-playground?server=Demo%20MCP%2001', p => p.getByRole('button', { name: 'Go', exact: true }), async (p, save) => {
    await selectOption(p, p.getByRole('combobox', { name: 'Function', exact: true }), 'tool_01');
    await expect(p.getByRole('button', { name: 'Go', exact: true })).toBeEnabled();
    await p.getByRole('button', { name: 'Go', exact: true }).click();
    await expect(p.locator('.mcp-result')).toContainText('Deterministic MCP response', { timeout: 15000 });
    await save('mcp-playground-result');
  });

  screen('knowledge-stores', '/knowledge-stores', p => p.getByRole('button', { name: 'New store' }), async (p, save) => {
    const stores = p.locator('.knowledge-store-row');
    if (await stores.count()) await stores.first().click();
    else await p.getByRole('button', { name: 'New store' }).click();
    await expect(p.getByLabel('Name', { exact: true })).toBeVisible();
    await save('knowledge-store-detail');
  });
  screen('application-settings', '/app-settings', p => p.getByRole('button', { name: 'Save application settings' }));
  screen('vector-search', '/vector-search', p => p.getByRole('button', { name: 'Search', exact: true }));
  screen('todo-profiles', '/todo-provider-profiles', p => p.getByRole('button', { name: 'Add Todo Profile' }));
  screen('skills-profiles', '/agent-skills-profiles', p => p.getByRole('button', { name: 'Add profile' }));
  screen('saved-chats', '/chats', p => p.locator('.multi-chat-layout[data-layout-ready="true"]'), async (p, save) => { await showOpenChats(p); await save('unified-saved-chats'); });

}


// These assertions apply to the new workspace, not the legacy screenshot baseline.
if (verify) {
  const workspaceSizes = [[1920,1080], [1366,768], [1024,768], [390,844]];

  async function workspaceGeometry(page) {
    return page.evaluate(() => {
      const rect = selector => {
        const node = document.querySelector(selector);
        const box = node.getBoundingClientRect();
        return { top: box.top, bottom: box.bottom, left: box.left, right: box.right, height: box.height,
          position: getComputedStyle(node).position, overflowY: getComputedStyle(node).overflowY,
          clientHeight: node.clientHeight, scrollHeight: node.scrollHeight };
      };
      return {
        messages: rect('.chat-messages-container'),
        composer: rect('.chat-input-panel'),
        workspace: rect('.chat-workspace'),
        chats: rect(document.querySelector('.open-chat-tree') ? '.open-chat-tree' : '.open-chat-list'),
        toolbar: document.querySelector('.application-toolbar') ? rect('.application-toolbar') : { bottom: 0 },
        pageWidth: document.scrollingElement.scrollWidth,
        pageHeight: document.scrollingElement.scrollHeight,
        viewportWidth: innerWidth, viewportHeight: innerHeight
      };
    });
  }

  async function assertWorkspace(page) {
    await expect.poll(async () => {
      const g = await workspaceGeometry(page);
      return g.messages.height > 0 && g.composer.height > 0 &&
        g.messages.top >= g.toolbar.bottom - 2 &&
        g.messages.bottom <= g.composer.top + 2 &&
        g.composer.bottom <= g.workspace.bottom + 2 &&
        g.composer.left >= g.workspace.left - 2 &&
        g.composer.right <= g.workspace.right + 2 &&
        g.composer.bottom <= g.viewportHeight + 2 &&
        g.pageWidth <= g.viewportWidth + 2 &&
        g.pageHeight <= g.viewportHeight + 2;
    }).toBe(true);
    const g = await workspaceGeometry(page);
    expect(g.composer.position).not.toBe('fixed');
    expect(g.messages.overflowY).toBe('auto');
    expect(g.chats.overflowY).toBe('auto');
    expect(Math.abs(g.composer.bottom - g.workspace.bottom)).toBeLessThanOrEqual(2);
    return g;
  }

  async function startWorkspace(page) {
    const start = launchControl(page);
    await selectFixtureModel(page);
    await expect(start).toBeEnabled({ timeout: 30000 });
    await startEmpty(page);
    await expect(page.locator('.chat-workspace .chat-composer textarea')).toBeVisible({ timeout: 30000 });
  }

  async function assertPinned(scroll) {
    await expect.poll(() => scroll.evaluate(el => el.scrollHeight - el.clientHeight - el.scrollTop))
      .toBeLessThanOrEqual(24);
  }

  for (const [width, height] of workspaceSizes) for (const theme of ['dark','light']) {
    test('chat workspace ' + theme + ' ' + width + 'x' + height, async ({ page }) => {
      test.setTimeout(120000);
      const errors = [];
      page.on('pageerror', error => errors.push(error.message));
      await open(page, '/chat', p => launchControl(p), theme, width, height);
      await startWorkspace(page);
      try {
      const scroll = page.locator('.chat-messages-container');
      const composer = page.locator('.chat-workspace .chat-composer textarea');
      const initial = await assertWorkspace(page);
      await expect(page.locator('.application-toolbar')).toHaveCount(0);
      expect(initial.workspace.top).toBeLessThanOrEqual(2);
      expect((await page.locator('.chat-composer').boundingBox()).height).toBeLessThanOrEqual(56);
      await expect(page.locator('.chat-composer')).toHaveAttribute('data-expanded', 'false');
      await expect(page.getByRole('button', { name: 'Send message', exact: true })).toBeDisabled();
      await capture(page, theme, width, height, 'workspace-empty');

      await composer.fill(Array.from({ length: 30 }, (_, i) => 'Draft line ' + i).join('\n'));
      await expect.poll(async () => (await workspaceGeometry(page)).composer.height).toBeGreaterThan(initial.composer.height);
      const expanded = await assertWorkspace(page);
      await expect(page.locator('.chat-composer')).toHaveAttribute('data-expanded', 'true');
      expect(expanded.messages.height).toBeLessThan(initial.messages.height);
      await expect.poll(() => composer.evaluate(el => el.scrollHeight > el.clientHeight)).toBe(true);
      await composer.fill('Draft with attachment');
      await page.locator('.chat-composer input[type=file]').setInputFiles({
        name: 'workspace.txt', mimeType: 'text/plain', buffer: Buffer.from('Test attachment')
      });
      await expect(page.locator('.chat-composer-attachment')).toContainText('workspace.txt');
      await assertWorkspace(page);
      await capture(page, theme, width, height, 'workspace-attachment');
      await page.locator('.chat-composer-attachment button').click();
      await expect(page.locator('.chat-composer-attachment')).toHaveCount(0);

      const nav = page.getByRole('button', { name: 'Toggle open chats' });
      await nav.click();
      const changed = await assertWorkspace(page);
      if (width < 960) {
        expect(changed.workspace.left).toBeCloseTo(initial.workspace.left, 0);
        await dismissMobileChats(page);
      } else {
        expect(changed.workspace.left).toBeLessThan(initial.workspace.left);
        await expect(page.locator('.activity-bar')).not.toBeVisible();
        await nav.click();
      }
      await assertWorkspace(page);

      await composer.fill('workspace streaming fixture');
      await page.getByRole('button', { name: 'Send message', exact: true }).click();
      await expect(scroll.getByText('Workspace stream part 01', { exact: true })).toBeVisible({ timeout: 30000 });
      await assertPinned(scroll);
      await expect(scroll.getByText('Workspace stream part 08', { exact: true })).toBeVisible({ timeout: 30000 });
      await expect(page.getByRole('button', { name: 'Send message', exact: true })).toBeVisible();
      await assertPinned(scroll);
      const long = await assertWorkspace(page);
      expect(long.messages.scrollHeight).toBeGreaterThan(long.messages.clientHeight);

      // Sending from an older part of the transcript follows the new turn.
      // Scrolling back during streaming still intentionally pauses following.
      await scroll.hover();
      await page.mouse.wheel(0, -100000);
      await expect.poll(() => scroll.evaluate(el => el.scrollTop)).toBeLessThanOrEqual(2);
      await composer.fill('workspace streaming fixture again');
      await page.getByRole('button', { name: 'Send message', exact: true }).click();
      await assertPinned(scroll);
      await expect(scroll.getByText('Workspace stream part 01', { exact: true })).toHaveCount(2, { timeout: 30000 });
      await scroll.hover();
      await page.mouse.wheel(0, -100000);
      await expect.poll(() => scroll.evaluate(el => el.scrollTop)).toBeLessThanOrEqual(2);
      await expect(scroll.getByText('Workspace stream part 08', { exact: true })).toHaveCount(2, { timeout: 30000 });
      await expect(page.getByRole('button', { name: 'Send message', exact: true })).toBeVisible();
      expect(await scroll.evaluate(el => el.scrollTop)).toBeLessThanOrEqual(2);
      await scroll.evaluate(el => { el.scrollTop = el.scrollHeight; });
      await assertPinned(scroll);

      const inspector = page.getByRole('button', { name: 'Session Inspector', exact: true });
      const panel = page.getByRole('complementary', { name: 'Session Inspector' });
      await expect(inspector).toBeVisible();
      await expect(panel).toHaveCount(0);
      await expect(page.getByRole('button', { name: 'Select server and model' })).toHaveCount(0);
      await inspector.click();
      await expect(panel).toBeVisible();
      await expect(panel.getByRole('button', { name: 'Overview', exact: true })).toBeVisible();
      await expect.poll(() => panel.evaluate(el => {
        const body = el.parentElement;
        const overlay = body.clientWidth <= 720;
        return getComputedStyle(el).position === (overlay ? 'absolute' : 'relative');
      })).toBe(true);
      const tabs = panel.locator('.session-inspector-tabs');
      const traceTab = tabs.getByRole('button', { name: verify ? 'Trace' : 'Diagnostics', exact: true });
      await traceTab.click();
      await expect(panel.getByText(verify ? 'Trace' : 'Diagnostics', { exact: false }).first()).toBeVisible();
      if (verify) {
        const contextTab = tabs.getByRole('button', { name: 'Context', exact: true });
        await expect(panel.getByRole('button', { name: 'Context', exact: true })).toHaveCount(1);
        await expect(panel.getByRole('button', { name: 'Trace', exact: true })).toHaveCount(1);
        await expect(panel.getByRole('button', { name: 'Model context', exact: true })).toHaveCount(0);
        await expect(panel.locator('.context-toolbar')).toHaveCount(0);
        await contextTab.click();
        await expect(contextTab).toHaveAttribute('aria-pressed', 'true');
        await expect(panel.locator('.context-toolbar')).toBeVisible();
        await panel.getByText('Session context and resources', { exact: true }).click();
        await expect(panel.locator('.session-runtime-context')).toBeVisible();
        await traceTab.click();
        await expect(panel.locator('.context-toolbar')).toHaveCount(0);
      }
      const resize = panel.getByRole('separator', { name: 'Resize Session Inspector' });
      await resize.focus();
      await page.keyboard.press('ArrowLeft');
      await expect(resize).toHaveAttribute('aria-valuenow', '420');
      await capture(page, theme, width, height, 'workspace-inspectors');
      await panel.getByRole('button', { name: 'Close Session Inspector' }).click();
      await expect(panel).toHaveCount(0);
      await inspector.click();
      await expect(traceTab).toHaveAttribute('aria-pressed', 'true');
      await expect(resize).toHaveAttribute('aria-valuenow', '420');
      await panel.getByRole('button', { name: 'Close Session Inspector' }).click();
      await assertWorkspace(page);

      await composer.fill('Draft belonging to first session');
      await showOpenChats(page);
      await page.getByRole('button', { name: 'New chat', exact: true }).click();
      await dismissMobileChats(page);
      // The first launch already selected the fixture model. Wait for the
      // new launch's validation and use the persisted default, without
      // reopening the picker while the launch form is being mounted.
      const nextStart = launchControl(page);
      await expect(nextStart).toBeEnabled({ timeout: 30000 });
      await startEmpty(page);
      await expect(composer).toBeVisible({ timeout: 30000 });
      await expect(composer).toHaveValue('');
      await showOpenChats(page);
      await page.locator('.open-chat-live .open-chat-select[aria-current="false"]').first().click();
      await dismissMobileChats(page);
      await expect(composer).toHaveValue('Draft belonging to first session');
      await assertWorkspace(page);
      await capture(page, theme, width, height, 'workspace-restored');
      expect(errors).toEqual([]);
      } finally {
        await closeAllChats(page);
      }
    });
  }
}


// Capture the current navigation on both revisions.
const activity = page => page.locator('.activity-bar');
const activityLink = (page, label) => activity(page).getByRole('link', { name: label, exact: true });
const localLink = (page, route) => page.locator('#local-navigation a[href="' + route + '"]');
async function assertSection(page, label) {
  await expect(activity(page).locator('a[aria-current="page"]')).toHaveCount(1);
  await expect(activityLink(page, label)).toHaveAttribute('aria-current', 'page');
}
async function showLocal(page) {
  if (!(await page.locator('#local-navigation').isVisible()))
    await page.getByRole('button', { name: 'Toggle section navigation' }).click();
  await expect(page.locator('#local-navigation')).toBeVisible();
}
for (const [width, height] of sizes) for (const theme of ['dark', 'light']) {
  test('navigation evidence ' + theme + ' ' + width + 'x' + height, async ({ page }) => {
    await open(page, '/chat', p => launchControl(p), theme, width, height);
    await showOpenChats(page);
    await assertSection(page, 'Chats');
    expect((await activity(page).boundingBox()).width).toBe(48);
    const hasMemory = verify || await activityLink(page, 'Memory').count() > 0;
    await expect(activity(page).getByRole('link')).toHaveCount(hasMemory ? 7 : 6);
    for (const label of ['Chats', 'Workflows', 'Scheduled Tasks', 'Agents', 'Knowledge', ...(hasMemory ? ['Memory'] : []), 'Settings'])
      await expect(activityLink(page, label)).toHaveAttribute('title', label);
    await expect(page.locator('#local-navigation')).toHaveCount(0);
    await capture(page, theme, width, height, 'navigation-default');
    await activityLink(page, 'Settings').click();
    await assertSection(page, 'Settings');
    await showLocal(page);
    await capture(page, theme, width, height, 'navigation-expanded');
    if (width < 960) {
      await localLink(page, '/models').focus();
      await page.keyboard.press('Escape');
      await expect(page.locator('#local-navigation')).not.toBeVisible();
    }
  });
}

if (verify) {
  test('activity routes, keyboard, history and local navigation', async ({ page }) => {
    test.setTimeout(180000);
    await open(page, '/chat', p => launchControl(p), 'dark', 1280, 800);
    for (const [label, route] of [['Workflows','/workflow-definitions'], ['Scheduled Tasks','/scheduled-tasks'],
      ['Agents','/agent-templates'], ['Knowledge','/knowledge-stores'], ['Memory','/memory'], ['Settings','/app-settings']]) {
      await activityLink(page, label).focus();
      await page.keyboard.press('Enter');
      await expect(page).toHaveURL(baseUrl + route);
      await assertSection(page, label);
      await expect(page.getByText('Page not found', { exact: true })).toHaveCount(0);
    }
    for (const [label, routes] of Object.entries({
      Agents: ['/agent-templates', '/plugins', '/agent-skills-profiles'],
      Settings: ['/llm-servers', '/models', '/mcp-servers', '/mcp-playground', '/agent-capabilities', '/app-settings']
    })) {
      await activityLink(page, label).click();
      for (const route of routes) {
        await localLink(page, route).click();
        await expect(page).toHaveURL(baseUrl + route);
        await assertSection(page, label);
        await expect(localLink(page, route)).toHaveAttribute('aria-current', 'page');
        await expect(page.getByText('Page not found', { exact: true })).toHaveCount(0);
      }
    }
    const beforeTheme = await surface(page);
    await page.getByText('Dark theme', { exact: true }).click();
    await expect.poll(() => surface(page)).not.toBe(beforeTheme);
    await page.goBack();
    await assertSection(page, 'Settings');
    await expect(localLink(page, '/agent-capabilities')).toHaveAttribute('aria-current', 'page');
    await page.goForward();
    await expect(localLink(page, '/app-settings')).toHaveAttribute('aria-current', 'page');
    for (const route of ['/', '/chat', '/chat-agentic', '/chats']) {
      await page.goto(baseUrl + route);
      await assertSection(page, 'Chats');
      await expect(page.locator('#local-navigation')).toHaveCount(0);
    }
  });

  test('chat sidebar pointer resize, keyboard resize, persistence and responsive overlay', async ({ page }) => {
    await open(page, '/chat', p => launchControl(p), 'dark', 1280, 800);
    const sidebar = page.locator('.chat-navigation-panel');
    const toggle = page.getByRole('button', { name: 'Toggle open chats' });
    const handle = page.getByRole('separator', { name: 'Resize open chats' });
    const workspace = page.locator('.multi-chat-content');
    expect((await sidebar.boundingBox()).width).toBe(308);
    const handleRect = await handle.boundingBox();
    await page.mouse.move(handleRect.x + 3, handleRect.y + 20);
    await page.mouse.down();
    await page.mouse.move(handleRect.x + 83, handleRect.y + 20);
    await page.mouse.up();
    await expect(handle).toHaveAttribute('aria-valuenow', '340');
    await handle.press('ArrowRight');
    await expect(handle).toHaveAttribute('aria-valuenow', '350');
    const withPanel = (await workspace.boundingBox()).width;
    await toggle.click();
    await expect(sidebar).not.toBeVisible();
    await expect(page.locator('.activity-bar')).not.toBeVisible();
    expect((await workspace.boundingBox()).width).toBeGreaterThan(withPanel);
    await page.reload();
    await expect(page.locator('[data-layout-ready="true"]')).toBeAttached();
    await expect(toggle).toHaveAttribute('aria-expanded', 'false');
    await toggle.click();
    expect((await sidebar.boundingBox()).width).toBe(398);
    await page.setViewportSize({ width: 390, height: 844 });
    await expect(sidebar).not.toBeVisible();
    const narrow = await workspace.boundingBox();
    await toggle.click();
    await expect(sidebar).toBeVisible();
    expect((await workspace.boundingBox()).width).toBe(narrow.width);
    await dismissMobileChats(page);
    await expect(sidebar).not.toBeVisible();
    await page.setViewportSize({ width: 1280, height: 800 });
    await expect(sidebar).toBeVisible();
    expect((await sidebar.boundingBox()).width).toBe(398);
  });

  test('navigation keeps active chat session and draft when switching pages', async ({ page }) => {
    test.setTimeout(120000);
    await open(page, '/chat', p => launchControl(p), 'dark', 1280, 800);
    await selectFixtureModel(page);
    await startEmpty(page);
    const composer = page.locator('.chat-workspace .chat-composer textarea');
    await expect(composer).toBeVisible({ timeout: 30000 });
    try {
      await composer.fill('Draft retained across navigation');
      const count = await page.locator('.open-chat-live').count();
      await page.getByRole('button', { name: 'Toggle open chats' }).click();
      await expect(composer).toHaveValue('Draft retained across navigation');
      await showOpenChats(page);
      await activityLink(page, 'Settings').click();
      await assertSection(page, 'Settings');
      await activityLink(page, 'Chats').click();
      await expect(composer).toBeVisible({ timeout: 30000 });
      await expect(composer).toHaveValue('Draft retained across navigation');
      await showOpenChats(page);
      await expect(page.locator('.open-chat-live')).toHaveCount(count);
      await composer.fill('workspace streaming fixture');
      await page.getByRole('button', { name: 'Send message', exact: true }).click();
      await expect(page.locator('.chat-messages-container').getByText('Workspace stream part 01', { exact: true })).toBeVisible({ timeout: 30000 });
      await activityLink(page, 'Workflows').click();
      await assertSection(page, 'Workflows');
      await activityLink(page, 'Chats').click();
      await expect(page.locator('.chat-messages-container').getByText('Workspace stream part 08', { exact: true })).toBeVisible({ timeout: 30000 });
    } finally {
      if (!(await composer.isVisible())) await page.goto(baseUrl + '/chat');
      await closeAllChats(page);
    }
  });
}

if (verify) {
  for (const theme of ['dark', 'light']) {
    test('compact chat tree context actions ' + theme, async ({ page }) => {
      test.setTimeout(180000);
      const width = 1280, height = 800;
      await open(page, '/chat', p => launchControl(p), theme, width, height);
      const sidebar = page.locator('.open-chat-list');
      const rows = sidebar.locator('.open-chat-live');
      const menu = page.locator('.open-chat-context-menu:visible');
      const findRow = title => rows.filter({ has: page.getByText(title, { exact: true }) });
      const action = (r, name) => r.getByRole('button', { name: 'Actions for ' + name });
      const select = r => r.locator('.open-chat-select');
      const selectedRow = () => rows.filter({ has: page.locator('.open-chat-select[aria-current="true"]') });
      const launch = async () => {
        const start = launchControl(page);
        await expect(start).toBeEnabled({ timeout: 30000 });
        await startEmpty(page);
        await expect(page.locator('.chat-workspace .chat-composer textarea')).toBeVisible({ timeout: 30000 });
      };
      const rename = async (r, title) => {
        await select(r).click({ button: 'right' });
        await expect(menu).toBeVisible();
        await menu.getByText('Rename', { exact: true }).click();
        const editor = dialog(page);
        await editor.getByLabel('Chat name').fill(title);
        await editor.getByRole('button', { name: 'Save', exact: true }).click();
        await expect(findRow(title)).toHaveCount(1);
      };

      try {
        await selectFixtureModel(page);
        await launch();
        await expect(rows).toHaveCount(1);
        const firstTitle = 'Coordinator with a deliberately long descriptive name for ellipsis';
        await rename(rows.first(), firstTitle);
        await sidebar.getByRole('button', { name: 'New chat', exact: true }).click();
        await launch();
        await expect(rows).toHaveCount(2);
        await rename(selectedRow(), 'Independent root');
        const root = findRow(firstTitle);
        const independent = findRow('Independent root');

        await expect(select(independent)).toHaveAttribute('aria-current', 'true');
        await action(root, firstTitle).click();
        await expect(menu).toBeVisible();
        await expect(select(independent)).toHaveAttribute('aria-current', 'true');
        const menuGeometry = await menu.locator('.mud-menu-item').evaluateAll(items => items.map(item => {
          const icon = item.querySelector('svg');
          const range = document.createRange();
          const walker = document.createTreeWalker(item, NodeFilter.SHOW_TEXT);
          let node;
          while ((node = walker.nextNode())) if (node.textContent.trim()) break;
          if (!node || !icon) return null;
          range.selectNodeContents(node);
          const ir = icon.getBoundingClientRect(), tr = range.getBoundingClientRect();
          return { iconRight: ir.right, iconY: (ir.top + ir.bottom) / 2,
                   textLeft: tr.left, textY: (tr.top + tr.bottom) / 2,
                   textLines: range.getClientRects().length };
        }));
        expect(menuGeometry.length).toBe(4);
        for (const item of menuGeometry) {
          expect(item).not.toBeNull();
          expect(item.textLeft).toBeGreaterThanOrEqual(item.iconRight);
          expect(Math.abs(item.textY - item.iconY)).toBeLessThan(3);
          expect(item.textLines).toBe(1);
          expect(Math.abs(item.textLeft - menuGeometry[0].textLeft)).toBeLessThan(2);
        }
        await capture(page, theme, width, height, 'compact-chat-context-menu');
        await page.keyboard.press('Escape');
        await expect(menu).not.toBeVisible();
        await select(root).click({ button: 'right' });
        await expect(menu).toBeVisible();
        await page.keyboard.press('Escape');
        await expect(menu).not.toBeVisible();
        await expect(select(independent)).toHaveAttribute('aria-current', 'true');

        await select(root).click({ button: 'right' });
        await menu.getByText('New child chat', { exact: true }).click();
        await launch();
        await expect(rows).toHaveCount(3);
        await rename(selectedRow(), 'Research child');
        const child = findRow('Research child');
        await select(independent).click();
        await root.getByRole('button', { name: 'Collapse ' + firstTitle }).click();
        await expect(child).toHaveCount(0);

        await select(root).click({ button: 'right' });
        await menu.getByText('New child chat', { exact: true }).click();
        await launch();
        await expect(rows).toHaveCount(4);
        await rename(selectedRow(), 'Second child');
        await expect(child).toBeVisible();

        await select(independent).click();
        await select(child).click({ button: 'right' });
        await menu.getByText('New child chat', { exact: true }).click();
        await launch();
        await expect(rows).toHaveCount(5);
        await rename(selectedRow(), 'Nested reviewer');
        const nested = findRow('Nested reviewer');
        const geometry = await rows.evaluateAll(items => {
          const ancestors = [];
          return items.map(item => {
            const title = item.querySelector('.open-chat-title');
            const indent = parseFloat(getComputedStyle(item).paddingLeft);
            while (ancestors.length && ancestors.at(-1).indent >= indent) ancestors.pop();
            const parent = ancestors.at(-1)?.title ?? null;
            const name = title.textContent.trim();
            ancestors.push({ title: name, indent });
            return {
              title: name, parent, indent,
              height: item.getBoundingClientRect().height,
              overflow: getComputedStyle(title).textOverflow
            };
          });
        });
        expect(geometry.map(({ title, parent, indent }) => ({ title, parent, indent })))
          .toEqual(expect.arrayContaining([
            { title: firstTitle, parent: null, indent: 0 },
            { title: 'Independent root', parent: null, indent: 0 },
            { title: 'Research child', parent: firstTitle, indent: 14 },
            { title: 'Second child', parent: firstTitle, indent: 14 },
            { title: 'Nested reviewer', parent: 'Research child', indent: 28 }
          ]));
        expect(geometry).toHaveLength(5);
        for (const item of geometry) {
          expect(item.height).toBeCloseTo(28, 0);
          expect(item.overflow).toBe('ellipsis');
        }
        await expect(sidebar.getByRole('button', { name: 'New child chat', exact: true })).toHaveCount(0);
        await capture(page, theme, width, height, 'compact-chat-tree');
        await select(independent).click();
        await action(nested, 'Nested reviewer').click();
        await menu.getByText('Close chat', { exact: true }).click();
        await expect(rows).toHaveCount(4);
        await expect(select(independent)).toHaveAttribute('aria-current', 'true');
      } finally {
        await closeAllChats(page);
      }
    });
  }
}


test('ToDot delivery preserves Markdown reading alignment in both request and result bubbles', async ({ page }) => {
  test.setTimeout(180000);
  await page.setViewportSize({ width: 1920, height: 1080 });
  await page.goto(baseUrl + '/agent-templates');
  const launch = page.getByRole('button', { name: 'Start chat with ToDot', exact: true });
  await expect(launch).toBeVisible({ timeout: 30000 });
  await launch.click();
  await expect(page.locator('.agent-hierarchy-picker-button').first()).toContainText('ToDot', { timeout: 30000 });
  await selectFixtureModel(page);
  const input = page.locator('.chat-composer textarea');
  await input.fill('Route the nested Markdown fixture.\n\n- Human item\n  - Human nested item');
  await page.getByRole('button', { name: 'Send message', exact: true }).click();

  const root = page.locator('.chat-messages-content');
  const result = root.locator('.chat-message').filter({
    has: page.getByRole('button', { name: 'From Markdown fixture', exact: true })
  });
  const human = root.locator('.chat-message').filter({
    has: page.locator('.chat-markdown-content').getByText('Human nested item', { exact: true })
  }).first();
  const markdown = result.locator('.chat-markdown-content');
  await expect(markdown.getByText('Nested item', { exact: true })).toBeVisible({ timeout: 60000 });
  await expect(markdown.getByText('Ordered item', { exact: true })).toBeVisible();
  await expect(markdown.locator('h1')).toHaveText('Design system sample');
  await expect(markdown.locator('pre code')).toContainText('longIdentifierForVisualVerification');
  await expect(markdown.locator('table')).toContainText('Success');
  await expect(markdown.locator('ol')).toHaveAttribute('start', '3');
  await expect(markdown.locator('ul ul li')).toContainText('Nested item');
  await expect(result.locator('.todot-routing-details pre')).not.toBeVisible();
  await expect(human).toHaveClass(/mudx-chat-end/);

  async function checkAlignment(locator) {
    // The marker and the text belong on the same side of each nested row.
    const metrics = await locator.locator('.chat-markdown-content').evaluate(el => ({
      textAlign: getComputedStyle(el).textAlign,
      rows: [...el.querySelectorAll('li')].map(li => ({
        align: getComputedStyle(li).textAlign,
        direction: getComputedStyle(li).direction,
        marker: getComputedStyle(li).listStyleType,
        before: getComputedStyle(li, '::before').content,
        ordered: li.parentElement.tagName === 'OL',
        task: !!li.querySelector(':scope > input[type="checkbox"], :scope > p > input[type="checkbox"]')
      })),
      orderedStart: el.querySelector('ol')?.start,
      code: [...el.querySelectorAll('pre')].map(pre => ({
        scroll: getComputedStyle(pre).overflowX,
        whitespace: getComputedStyle(pre.querySelector('code')).whiteSpace,
        tabSize: getComputedStyle(pre.querySelector('code')).tabSize
      })),
      tables: [...el.querySelectorAll('table')].map(table => getComputedStyle(table).overflowX)
    }));
    if (verify) {
      expect(['start', 'left']).toContain(metrics.textAlign);
      expect(metrics.rows.length).toBeGreaterThan(0);
      for (const row of metrics.rows) {
        expect(['start', 'left']).toContain(row.align);
        expect(row.direction).toBe('ltr');
        expect(['none', 'normal']).toContain(row.before);
        if (row.task) expect(row.marker).toBe('none');
        else if (row.ordered) expect(row.marker).toBe('decimal');
        else expect(['disc', 'circle', 'square']).toContain(row.marker);
      }
      for (const code of metrics.code) {
        expect(code.scroll).toBe('auto');
        expect(code.whitespace).toBe('pre');
        expect(code.tabSize).toBe('4');
      }
      for (const overflow of metrics.tables) expect(overflow).toBe('auto');
      if (metrics.orderedStart !== undefined) expect(metrics.orderedStart).toBe(3);
    }
  }

  if (verify) {
    await expect(result).toHaveClass(/mudx-chat-start/);
    await expect(result.locator('.chat-user-bubble')).toHaveCount(0);
  }
  for (const theme of ['dark', 'light']) {
    if (theme === 'light') {
      const current = await surface(page);
      await themeButton(page).click();
      await expect.poll(() => surface(page)).not.toBe(current);
    }
    for (const [width, height] of sizes) {
      await page.setViewportSize({ width, height });
      await dismissMobileChats(page);
      await result.scrollIntoViewIfNeeded();
      await checkAlignment(result);
      await checkAlignment(human);
      // A resize changes the responsive chat shell asynchronously. Wait for
      // its actual viewport geometry before collecting the strict screenshot metrics.
      if (verify) await expect.poll(() => page.evaluate(() => document.documentElement.scrollWidth))
        .toBeLessThanOrEqual(width + 2);
      await capture(page, theme, width, height, 'todot-delivered-markdown');
    }
    await page.setViewportSize({ width: 1920, height: 1080 });
  }

  // Open the related chat through its visible source link, not an internal API.
  await result.getByRole('button', { name: 'From Markdown fixture', exact: true }).click();
  const request = root.locator('.chat-message').filter({
    has: page.getByRole('button', { name: 'From ToDot', exact: true })
  });
  await expect(request).toContainText('Return the nested Markdown fixture.', { timeout: 30000 });
  await expect(request).toHaveClass(/mudx-chat-end/);
  await expect(request.locator('.todot-routing-details pre')).not.toBeVisible();
  await request.scrollIntoViewIfNeeded();
  await capture(page, 'light', 1920, 1080, 'todot-incoming-request');
  await closeAllChats(page);
});


test('ToDot surfaces a real blocking topic question from its root', async ({ page }) => {
  test.skip(!verify, 'Root pending topic actions are part of the after revision.');
  test.setTimeout(120000);
  await page.setViewportSize({ width: 1920, height: 1080 });
  await page.goto(baseUrl + '/agent-templates');
  const launch = page.getByRole('button', { name: 'Start chat with ToDot', exact: true });
  await expect(launch).toBeVisible({ timeout: 30000 });
  await launch.click();
  await expect(page.locator('.agent-hierarchy-picker-button').first()).toContainText('ToDot', { timeout: 30000 });
  await selectFixtureModel(page);
  await page.locator('.chat-composer textarea').fill('Route the pending question fixture.');
  await page.getByRole('button', { name: 'Send message', exact: true }).click();
  const review = page.getByRole('button', { name: 'Review question', exact: true });
  await expect(review).toBeVisible({ timeout: 30000 });
  await expect(page.getByText('Question fixture requires your input.', { exact: false })).toBeVisible();
  await review.click();
  // The existing child input dialog auto-opens on selection; its question must be the actual one.
  await expect(page.getByText('Which sample value should I use?', { exact: true })).toBeVisible({ timeout: 30000 });
  await expect(page.getByRole('textbox', { name: 'Your answer' })).toBeVisible();
  await page.getByRole('textbox', { name: 'Your answer' }).fill('Cerulean');
  const dialog = page.locator('.mud-dialog:visible');
  await dialog.getByRole('button', { name: "Reply", exact: true }).click();
  await expect(dialog).not.toBeVisible({ timeout: 30000 });
  // Wait for the actual returned result before closing. Closing a busy root while
  // a result is still queued intentionally lets the dispatcher restore that root.
  await showOpenChats(page);
  const rootRow = page.locator('.open-chat-list .open-chat-live').filter({
    has: page.getByRole('button', { name: 'ToDot', exact: true })
  });
  await rootRow.locator('.open-chat-select').click();
  const returned = page.locator('.chat-messages-content .chat-message').filter({
    has: page.getByRole('button', { name: 'From Question fixture', exact: true })
  });
  await expect(returned.getByText('Nested item', { exact: true })).toBeVisible({ timeout: 60000 });
  await expect(rootRow.getByRole('img', { name: 'Idle', exact: true })).toBeVisible({ timeout: 30000 });
  await closeAllChats(page);
});
