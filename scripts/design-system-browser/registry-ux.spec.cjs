const { test, expect } = require('@playwright/test');
const base = process.env.MCP_PICKER_BASE_URL || 'http://127.0.0.1:5080';
test.use({ viewport: { width: 1440, height: 900 }, actionTimeout: 20000 });
test('discover GitHub, decline password dialog, connect Microsoft Learn and use in same chat', async ({ page }) => {
  test.setTimeout(240000);
  await page.goto(base + '/chat');
  await page.locator('.open-chat-list').getByRole('button', { name: 'New chat' }).click();
  const input = page.locator('.chat-composer textarea');
  await expect(input).toBeVisible({ timeout: 30000 });
  const send = async text => {
    await input.fill(text);
    const button = page.getByRole('button', { name: 'Send message', exact: true });
    await expect(button).toBeEnabled({ timeout: 30000 });
    await button.click();
  };
  await send('connect github fixture');
  const dialog = page.locator('.mud-dialog:visible');
  await expect(dialog.getByText(/Connect io.github.github/)).toBeVisible({timeout: 60000});
  await expect(dialog.locator('input[type=password]')).toBeVisible();
  await dialog.getByRole('button', {name:'Decline',exact:true}).click();
  await expect(page.getByText('Connect turn finished', {exact:true})).toBeVisible({timeout: 30000});
  await send('connect learn fixture');
  await expect(dialog.getByText(/Connect com.microsoft\/microsoft-learn-mcp/)).toBeVisible({timeout: 60000});
  await dialog.getByRole('button', {name:'Submit',exact:true}).click();
  await expect(page.getByText('MCP connected for this chat: Microsoft Learn MCP', {exact:true})).toBeVisible({timeout: 90000});
  await send('query learn fixture');
  await expect(page.getByText('Documentation tool called', {exact:true})).toBeVisible({timeout: 90000});
  await expect(page.getByLabel('Chat messages').getByText('connect github fixture', {exact:true})).toBeVisible();
});
