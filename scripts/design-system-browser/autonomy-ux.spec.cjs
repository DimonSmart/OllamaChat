const { test, expect } = require('@playwright/test');
const base = process.env.MCP_PICKER_BASE_URL || 'http://127.0.0.1:5080';
test.use({ viewport: { width: 1440, height: 900 }, actionTimeout: 15000 });
test('agent creates a mark and timer, timer wakes the saved chat and agent rewinds', async ({ page }) => {
  test.setTimeout(180000);
  await page.goto(base + '/chat');
  await page.locator('.open-chat-list').getByRole('button', { name: 'New chat' }).click();
  const input = page.locator('.chat-composer textarea');
  await expect(input).toBeVisible({ timeout: 30000 });
  await input.fill('autonomy setup');
  await page.getByRole('button', { name: 'Send message', exact: true }).click();
  await expect(page.getByText('Monitoring configured', { exact: true })).toBeVisible({ timeout: 30000 });
  await expect(page.getByLabel('Context mark watch; 0 successful transitions')).toBeVisible({ timeout: 30000 });
  const schedule = page.locator('.mcp-call').filter({ has: page.locator('.mcp-call-summary').filter({ hasText: 'Schedule' }) });
  await expect(schedule).toHaveCount(1);
  await schedule.locator('.mcp-call-summary').click();
  const request = schedule.locator('.mcp-call-pre').first();
  await expect(request).toContainText('Проверь сборку');
  await expect(request).not.toContainText('\\u04');
  const durationText = await schedule.locator('.mcp-call-summary span.mud-text-secondary').innerText();
  expect(Number.parseFloat(durationText.replace(',', '.'))).toBeLessThan(120);

  const row = page.locator('.open-chat-row').filter({ hasText: 'autonomy setup' });
  await expect(row.getByLabel('Scheduled wakeup')).toBeVisible({ timeout: 30000 });
  await page.goto(base + '/scheduled-tasks');
  const task = page.getByRole('row').filter({ hasText: 'Build watch' });
  await expect(task).toBeVisible({ timeout: 30000 });
  await expect(task.getByText(/Chat:/)).toBeVisible();
  await task.getByRole('button',{name:'Run Now',exact:true}).click();
  await expect(task.getByText('Completed',{exact:true})).toBeVisible({timeout:30000});
  // The next turn must be triggered by Quartz, not by another button click.
  await expect(task.getByText('Last: —',{exact:true})).toHaveCount(0,{timeout:90000});
  await expect(task.getByRole('button',{name:'Run Now',exact:true})).toBeEnabled({timeout:30000});
  await task.getByRole('button',{name:'History',exact:true}).click();
  await expect(page.locator('.mud-dialog:visible').getByText(/· Completed/)).toHaveCount(2);
  await page.locator('.mud-dialog:visible').getByRole('button',{name:'Close',exact:true}).last().click();
  await task.getByRole('switch').click();
  await expect(task.getByText('Disabled',{exact:true})).toBeVisible();
  await page.goto(base + '/chat');
  await row.locator('.open-chat-select').click();
  await expect(page.getByText('No build change',{exact:true})).toHaveCount(2);
  await expect(page.getByLabel('Context mark watch; 2 successful transitions')).toBeVisible();
  await expect(page.getByLabel('Rewind to watch; 1 successful transitions')).toBeVisible();
  await expect(page.getByLabel('Rewind to watch; 2 successful transitions')).toBeVisible();
  const markLine = page.getByLabel('Context mark watch; 2 successful transitions');
  await expect(markLine).toContainText('×2');
  await expect(page.locator('.chat-message-bubble').filter({ has: markLine })).toHaveCount(1);
  await expect(page.locator('.context-mark-line')).toHaveCount(0);
  for (const width of [1440, 390]) {
    await page.setViewportSize({ width, height: 900 });
    const geometry = await markLine.evaluate(el => ({ display: getComputedStyle(el).display, width: el.clientWidth, scroll: el.scrollWidth }));
    expect(['flex', 'inline-flex']).toContain(geometry.display);
    expect(geometry.scroll).toBeLessThanOrEqual(geometry.width + 1);
  }
});
