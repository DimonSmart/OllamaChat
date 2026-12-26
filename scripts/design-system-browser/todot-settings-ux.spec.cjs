const { test, expect } = require('@playwright/test');
const fs = require('node:fs');
const path = require('node:path');
const base = process.env.MCP_PICKER_BASE_URL || 'http://127.0.0.1:5080';
const storage = process.env.OLLAMACHAT_STORAGE_ROOT;

test.use({ viewport: { width: 1280, height: 800 }, actionTimeout: 15000 });

async function selectOption(page, trigger, optionText) {
  await expect(trigger).toBeVisible({ timeout: 30000 });
  await expect(trigger).toBeEnabled();
  if (await trigger.getAttribute('aria-expanded') !== 'true') await trigger.click();
  await expect(trigger).toHaveAttribute('aria-expanded', 'true');
  const listId = await trigger.getAttribute('aria-controls');
  expect(listId).toBeTruthy();
  const list = page.locator('[id="' + listId + '"]');
  await expect(list).toBeVisible();
  await list.getByText(optionText, { exact: true }).click();
  await expect(list).not.toBeVisible();
}

test('ToDot allows saved agents, each with its own sandbox, and persists the approved workspace', async ({ page }, testInfo) => {
  test.skip(process.env.VISUAL_REVISION !== 'after' || !storage, 'Requires the isolated after-revision visual fixture.');
  test.setTimeout(120000);
  const workspaceName = 'ToDot visual fixture base';
  const agentName = 'Programming/C# Code Assistant';
  const questionAgentId = '1a90eda6-3a4d-45cd-b17b-76af055ea381';
  const settingsFile = path.join(storage, 'UserData', 'user_settings.json');
  const agentsFile = path.join(storage, 'UserData', 'agent_templates.json');
  const policy = () => JSON.parse(fs.readFileSync(settingsFile, 'utf8')).toDotRouting;
  const savedAgent = () => JSON.parse(fs.readFileSync(agentsFile, 'utf8')).find(agent => (agent.AgentName ?? agent.agentName) === agentName);
  fs.mkdirSync(path.join(storage, 'Workspaces'), { recursive: true });
  const save = page.getByRole('button', { name: 'Save application settings' });
  const missingWorkspace = page.getByText('Workspace-dependent topic agents are unavailable until a base workspace is selected.', { exact: true });
  const missingSandbox = page.getByText('Set Default sandbox profile in Agents for each shell-enabled topic agent before delegation.', { exact: true });
  const modal = page.locator('.mud-dialog:visible');

  await page.goto(base + '/app-settings');
  await expect(save).toBeVisible({ timeout: 30000 });
  await page.getByRole('button', { name: 'Allow topic agent', exact: true }).click();
  await page.getByRole('textbox', { name: 'Search agents' }).fill('C# Code Assistant');
  await page.locator(`button[title="${agentName}"]`).click();
  await expect(page.getByText(agentName, { exact: true })).toBeVisible();
  await expect(missingWorkspace).toBeVisible();
  await expect(missingSandbox).toBeVisible();
  await expect(page.getByRole('combobox', { name: 'Topic sandbox profile', exact: true })).toHaveCount(0);
  // Incomplete policy is retained for configuration, but launch remains unavailable until resources exist.
  await save.click();
  await expect(page.getByText('Application settings saved successfully', { exact: true })).toBeVisible();
  await page.reload();
  await expect(missingWorkspace).toBeVisible({ timeout: 30000 });
  await expect(missingSandbox).toBeVisible();
  expect(policy().agentTemplateIds).toHaveLength(2);
  expect(policy().agentTemplateIds).toContain(questionAgentId);
  expect(policy().workspaceId).toBeNull();
  expect(policy()).not.toHaveProperty('sandboxProfileId');

  await page.goto(base + '/agent-templates');
  const search = page.getByPlaceholder('Search agent templates...');
  await expect(search).toBeVisible({ timeout: 30000 });
  await search.fill('C# Code Assistant');
  const edit = page.locator(`[data-agent-name="${agentName}"]`).getByRole('button', { name: 'Edit template' });
  await expect(edit).toBeVisible({ timeout: 30000 });
  await edit.click();
  await expect(modal).toBeVisible();
  await modal.getByText('Tools', { exact: true }).click();
  const defaultSandbox = modal.getByRole('combobox', { name: 'Default sandbox profile', exact: true });
  await selectOption(page, defaultSandbox, '.NET 10 Small');
  await modal.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(modal).not.toBeVisible();
  const configuredSandboxId = savedAgent().DefaultSandboxProfileId ?? savedAgent().defaultSandboxProfileId;
  expect(configuredSandboxId).toBeTruthy();
  await page.reload();
  await expect(search).toBeVisible({ timeout: 30000 });
  await search.fill('C# Code Assistant');
  await expect(edit).toBeVisible({ timeout: 30000 });
  await edit.click();
  await modal.getByText('Tools', { exact: true }).click();
  await expect(defaultSandbox).toHaveValue('.NET 10 Small');
  await modal.getByRole('button', { name: 'Cancel', exact: true }).click();

  await page.goto(base + '/app-settings');
  await expect(missingWorkspace).toBeVisible({ timeout: 30000 });
  await expect(missingSandbox).toHaveCount(0);
  await page.getByRole('button', { name: 'Browse...', exact: true }).click();
  await expect(modal).toBeVisible();
  const name = modal.getByLabel('Save current as...', { exact: true });
  await name.fill(workspaceName);
  await name.press('Tab');
  await modal.getByRole('button', { name: 'Save Current', exact: true }).click();
  await expect(modal.getByRole('button').filter({ hasText: workspaceName }).first()).toBeVisible();
  await modal.getByRole('button', { name: 'Select', exact: true }).click();
  await expect(modal).not.toBeVisible();
  await expect(missingWorkspace).toHaveCount(0);
  await save.click();
  await expect(page.getByText('Application settings saved successfully', { exact: true })).toBeVisible();
  const complete = policy();
  expect(complete.agentTemplateIds).toHaveLength(2);
  expect(complete.agentTemplateIds).toContain(questionAgentId);
  expect(complete.workspaceId).toBeTruthy();
  expect(complete).not.toHaveProperty('sandboxProfileId');
  await page.reload();
  await expect(page.getByText(agentName, { exact: true })).toBeVisible({ timeout: 30000 });
  await expect(missingWorkspace).toHaveCount(0);
  await expect(missingSandbox).toHaveCount(0);
  await expect(page.getByRole('combobox', { name: 'Topic workspace base', exact: true })).toHaveValue(workspaceName);
  expect(policy()).toEqual(complete);
  expect(savedAgent().DefaultSandboxProfileId ?? savedAgent().defaultSandboxProfileId).toBe(configuredSandboxId);
  await page.getByText('Allow saved agents to handle persistent topics.', { exact: false }).scrollIntoViewIfNeeded();
  await page.screenshot({ path: testInfo.outputPath('todot-settings.png') });

  // The shared profile is an explicit opt-in, independent from isolated profile approval.
  const sharedProfile = page.getByRole('combobox', { name: 'Shared ToDot Docker profile', exact: true });
  const sharedAutomatic = page.getByRole('checkbox', { name: 'Auto-approve commands in the shared ToDot container', exact: true });
  await expect(sharedProfile).toHaveValue('Isolated topic containers');
  await expect(sharedAutomatic).toBeDisabled();
  await selectOption(page, sharedProfile, '.NET 10 Small');
  await expect(sharedAutomatic).not.toBeChecked();
  await sharedAutomatic.check();
  await save.click();
  await expect(page.getByText('Application settings saved successfully', { exact: true })).toBeVisible();
  await page.reload();
  await expect(sharedProfile).toHaveValue('.NET 10 Small');
  await expect(sharedAutomatic).toBeChecked();
  expect(policy().sharedSandboxProfileId).toBe(configuredSandboxId);
  expect(policy().sharedSandboxAutoApprove).toBe(true);
  await sharedAutomatic.uncheck();
  await selectOption(page, sharedProfile, 'Isolated topic containers');
  await save.click();
  await expect(page.getByText('Application settings saved successfully', { exact: true })).toBeVisible();
});


test('Docker shell auto-approval is opt-in and saved with only the selected profile', async ({ page }) => {
  test.skip(process.env.VISUAL_REVISION !== 'after' || !storage, 'Requires the isolated after-revision visual fixture.');
  const profilesFile = path.join(storage, 'UserData', 'sandbox_profiles.json');
  const savedProfile = () => JSON.parse(fs.readFileSync(profilesFile, 'utf8')).find(item => (item.Name ?? item.name) === '.NET 10 Small');
  const row = page.getByRole('row').filter({ hasText: '.NET 10 Small' });
  const edit = row.getByRole('button', { name: 'Edit profile', exact: true });
  const modal = page.locator('.mud-dialog:visible');
  const automatic = modal.getByRole('checkbox', { name: 'Automatically approve sandbox shell commands', exact: true });
  await page.goto(base + '/sandbox-profiles');
  await expect(edit).toBeVisible({ timeout: 30000 });
  await edit.click();
  await expect(automatic).not.toBeChecked();
  await automatic.check();
  await modal.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(modal).not.toBeVisible();
  expect(savedProfile().AutoApproveShellCommands ?? savedProfile().autoApproveShellCommands).toBe(true);
  await page.reload();
  await expect(edit).toBeVisible({ timeout: 30000 });
  await edit.click();
  await expect(automatic).toBeChecked();
  await automatic.uncheck();
  await modal.getByRole('button', { name: 'Save', exact: true }).click();
  await expect(modal).not.toBeVisible();
  expect(savedProfile().AutoApproveShellCommands ?? savedProfile().autoApproveShellCommands).toBe(false);
});
