const { test, expect } = require('@playwright/test');
const fs = require('node:fs');
const os = require('node:os');
const path = require('node:path');
const base = process.env.MCP_PICKER_BASE_URL || 'http://127.0.0.1:5080';
const output = path.join(path.resolve(process.env.VISUAL_EVIDENCE_DIR || 'visual-evidence'), 'plugins-skills');
const modal = page => page.locator('.mud-dialog:visible');

async function choose(page, trigger, value) {
  await expect(trigger).toBeEnabled({ timeout: 30000 });
  await trigger.click();
  await expect(trigger).toHaveAttribute('aria-expanded', 'true');
  await page.getByRole('option', { name: value, exact: true }).click();
}

test.use({ viewport: { width: 1280, height: 800 }, colorScheme: 'dark', actionTimeout: 15000 });
test('connect plugin, select it in a profile, and open explicit unsaved agent assignment', async ({ page }) => {
  test.setTimeout(120000);
  fs.mkdirSync(output, { recursive: true });
  const dir = fs.mkdtempSync(path.join(os.tmpdir(), 'ollamachat-plugins-ux-'));
  const name = 'UI plugin ' + path.basename(dir).slice(-6);
  const profileName = name + ' skills';
  fs.mkdirSync(path.join(dir, '.codex-plugin'));
  fs.mkdirSync(path.join(dir, 'skills', 'review'), { recursive: true });
  fs.writeFileSync(path.join(dir, '.codex-plugin', 'plugin.json'), JSON.stringify({
    name, version: '1.2.3', description: 'UI assignment fixture', skills: 'skills'
  }));
  fs.writeFileSync(path.join(dir, 'skills', 'review', 'SKILL.md'), '---\nname: review\ndescription: Review a fixture\n---\nReview the fixture.');
  try {
    await page.goto(base + '/plugins');
    const add = page.getByRole('button', { name: 'Add plugin', exact: true });
    await expect(add).toBeVisible({ timeout: 30000 });
    await expect(page.getByLabel('Repository or package URL')).not.toBeVisible();
    await expect(page.getByLabel('Plugin folder')).not.toBeVisible();
    await page.screenshot({ path: path.join(output, 'installed-list.png') });

    await add.click();
    await expect(modal(page)).toBeVisible();
    await expect(modal(page).getByRole('button', { name: 'Find plugins', exact: true })).toBeDisabled();
    await choose(page, modal(page).getByRole('combobox', { name: 'Source', exact: true }), 'Existing local folder');
    await modal(page).getByLabel('Plugin folder', { exact: true }).fill(dir);
    await page.screenshot({ path: path.join(output, 'add-local.png') });
    await modal(page).getByRole('button', { name: 'Connect folder', exact: true }).click();
    await expect(modal(page)).not.toBeVisible();
    const row = page.getByRole('row').filter({ hasText: name });
    await expect(row).toBeVisible();
    await expect(row).toContainText('1.2.3');
    await expect(row).not.toContainText(dir);
    await row.getByRole('button', { name: 'Plugin details' }).click();
    await expect(modal(page)).toContainText(dir);
    await expect(modal(page)).toContainText('review');
    await page.screenshot({ path: path.join(output, 'details.png') });
    await modal(page).getByRole('button', { name: 'Close', exact: true }).last().click();

    await row.getByText('Assign', { exact: true }).click();
    await expect(page).toHaveURL(/\/agent-skills-profiles\?plugin=/);
    await expect(page.getByText(/to a profile, then assign that profile to an agent\./)).toBeVisible({ timeout: 15000 });
    await expect(page.locator('strong').filter({ hasText: name })).toBeVisible();
    await page.getByRole('button', { name: 'Add profile', exact: true }).click();
    await expect(modal(page).getByRole('checkbox', { name: name + ' 1.2.3', exact: true })).toBeChecked();
    await modal(page).getByLabel('Name', { exact: true }).fill(profileName);
    await page.screenshot({ path: path.join(output, 'profile-editor.png') });
    await modal(page).getByRole('button', { name: 'Save', exact: true }).click();
    await expect(modal(page)).not.toBeVisible();
    const profileRow = page.getByRole('row').filter({ hasText: profileName });
    await expect(profileRow).toContainText(name);
    await profileRow.getByRole('button', { name: 'Assign agents', exact: true }).click();
    await expect(modal(page)).toContainText('Default Assistant');
    await page.screenshot({ path: path.join(output, 'assign-agent.png') });
    const assignToAgent = modal(page).locator('a[href*="skillsProfile="]').first();
    await expect(assignToAgent).toBeVisible();
    await assignToAgent.click();
    await expect(modal(page)).toBeVisible({ timeout: 30000 });
    await expect(modal(page).getByText(profileName, { exact: true })).toBeVisible();
    await modal(page).getByRole('button', { name: 'Cancel', exact: true }).click();
    await expect(modal(page)).not.toBeVisible();

    // Remove only the test registration; the profile keeps its explicit reference and files remain.
    await page.goto(base + '/plugins');
    await expect(row).toBeVisible({ timeout: 30000 });
    await row.getByRole('button', { name: 'Plugin actions' }).click();
    await page.getByText('Remove registration', { exact: true }).click();
    await expect(modal(page)).toContainText('Files are kept');
    await modal(page).getByRole('button', { name: 'Remove', exact: true }).click();
    await expect(row).toHaveCount(0);
    expect(fs.existsSync(path.join(dir, 'skills', 'review', 'SKILL.md'))).toBe(true);
    await page.goto(base + '/agent-skills-profiles');
    await expect(profileRow).toContainText('Unavailable plugin', { timeout: 30000 });
    await profileRow.getByRole('button', { name: 'Delete skills profile' }).click();
    await modal(page).getByRole('button', { name: 'Delete', exact: true }).click();
    await expect(profileRow).toHaveCount(0);
  } finally {
    fs.rmSync(dir, { recursive: true, force: true });
  }
});
