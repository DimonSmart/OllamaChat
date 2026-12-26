// Replays the actual synthetic checkpoints from ToDotDreamingLiveTests into an
// isolated running app. No fake memory document or image-rendered graph.
const { chromium, expect } = require('@playwright/test');
const fs = require('node:fs');
const path = require('node:path');
const assert = require('node:assert/strict');
const { spawn } = require('node:child_process');

const fixture = process.env.MEMORY_VISUAL_FIXTURE;
const storage = process.env.MEMORY_VISUAL_STORAGE;
const evidence = path.resolve(process.env.VISUAL_EVIDENCE_DIR || 'memory-evidence');
const base = process.env.MCP_PICKER_BASE_URL || 'http://127.0.0.1:5080';
assert(fixture && storage, 'Set MEMORY_VISUAL_FIXTURE and MEMORY_VISUAL_STORAGE to the separate synthetic fixture and isolated app data.');
assert(fs.existsSync(path.join(fixture, '.dot-dreaming-synthetic-fixture')), 'Only a generated synthetic checkpoint is permitted.');
assert.notEqual(path.resolve(fixture), path.resolve(storage));
const originalChats = path.join(fixture, 'Chats');
const targetChats = path.join(storage, 'Chats');
assert.equal(fs.readdirSync(targetChats).length, 0, 'Start with an empty isolated chat directory.');
fs.mkdirSync(evidence, { recursive: true });

(async () => {
    const browser = await chromium.launch({
        headless: true,
        ...(process.env.MEMORY_CHROMIUM ? { executablePath: process.env.MEMORY_CHROMIUM } : {}),
        args: ['--disable-dev-shm-usage', '--no-sandbox']
    });
    let model;
    const context = await browser.newContext({ viewport: { width: 1440, height: 900 }, colorScheme: 'dark' });
    const page = await context.newPage();
    const errors = [];
    page.on('pageerror', e => errors.push(e.message));
    async function shot(name, fullPage = false) {
        await page.mouse.move(700, 70);
        await page.waitForTimeout(300);
        await page.screenshot({ path: path.join(evidence, name + '.png'), fullPage, animations: 'disabled' });
    }
    async function checkControlHeights() {
        const measured = await page.locator('.memory-toolbar').evaluate(el => {
            const buttons = [...el.querySelectorAll('.mud-button-root')].filter(c => !c.closest('.mud-input'));
            const inputs = [...el.querySelectorAll('.mud-input.mud-input-outlined')];
            return [...buttons, ...inputs].filter(c => c.getBoundingClientRect().width > 0)
                .map(c => ({ label: c.getAttribute('aria-label') || c.textContent.trim().slice(0, 40), height: c.getBoundingClientRect().height }));
        });
        console.log('Memory toolbar:', JSON.stringify(measured));
        assert.equal(measured.length, 5);
        assert(measured.every(c => Math.abs(c.height - 40) <= 1), 'Toolbar control heights differ: ' + JSON.stringify(measured));
    }
    async function top() {
        await page.evaluate(() => { document.activeElement?.blur(); window.scrollTo(0, 0); });
        await page.mouse.move(700, 70);
        await page.waitForTimeout(500);
    }
    const refresh = async () => { await top(); await page.getByRole('button', { name: 'Refresh memory', exact: true }).click(); };
    async function toggleTheme() {
        await top();
        await page.getByRole('button', { name: 'Toggle light and dark theme' }).click();
        await top();
    }
    try {
        await page.goto(base + '/memory');
        await expect(page.getByText('No saved conversations yet.', { exact: false })).toBeVisible({ timeout: 30000 });
        await shot('01-no-chats');

        // Load the genuine stable transcript before its already-produced
        // Dreaming manifest is published into this isolated replay.
        for (const name of fs.readdirSync(originalChats)) {
            if (name === '.dreaming') continue;
            fs.cpSync(path.join(originalChats, name), path.join(targetChats, name), { recursive: true });
        }
        await refresh();
        await expect(page.getByText('3 topics · 0 memories · 0 archived messages')).toBeVisible({ timeout: 30000 });
        await checkControlHeights();
        await shot('02-topics-before-sleep');
        await page.getByRole('button', { name: 'FigVam 0 memories' }).click();
        await expect(page.getByRole('button', { name: 'Focus FigVam' })).toBeVisible();
        await page.getByRole('button', { name: 'Focus FigVam' }).click();
        await expect(page.locator('.memory-timeline .memory-timeline-row')).toHaveCount(12);
        await toggleTheme();
        const routed = page.locator('.memory-timeline .todot-routing-details').first();
        await expect(routed).toBeVisible();
        await expect(routed.locator('pre')).not.toBeVisible();
        await expect(page.locator('.memory-excerpt').first()).not.toContainText(/\[(?:ToDot|Dot) task/);
        await routed.locator('summary').click();
        await expect(routed.locator('pre')).toContainText(/\[(?:ToDot|Dot) task/);
        await expect(routed.locator('pre')).toBeVisible();
        await routed.locator('summary').click();
        await shot('03-original-timeline-before-sleep', true);

        // These are the original files and SQLite backup published by the
        // real Qwen3/E5 experiment; no episode is generated by the UI test.
        fs.cpSync(path.join(originalChats, '.dreaming'), path.join(targetChats, '.dreaming'), { recursive: true });
        await refresh();
        await expect(page.getByText('3 topics · 2 memories · 14 archived messages')).toBeVisible({ timeout: 30000 });
        const archivedRows = page.locator('.memory-archive-entry');
        await expect(archivedRows).toHaveCount(7);
        await top();
        await page.getByRole('button', { name: 'Map', exact: true }).click();
        await toggleTheme();
        await page.getByRole('button', { name: /OAuth investigation/ }).click();
        await expect(page.getByRole('complementary', { name: 'Memory details' }).getByText('3 source fragments')).toBeVisible();
        await shot('04-memory-map-after-sleep');
        await page.getByRole('button', { name: 'Show in timeline' }).click();
        await page.getByRole('button', { name: 'Focus FigVam' }).click();
        await expect(page.locator('.memory-timeline-row.is-selected')).toHaveCount(3);
        await expect(page.locator('.memory-timeline-row.is-connected')).not.toHaveCount(3);
        await toggleTheme();
        await page.locator('.memory-timeline-row.is-selected').first().scrollIntoViewIfNeeded();
        await shot('05-connected-fragments-after-sleep', true);

        // Narrow layout: horizontal scrolling is confined to the graph, not the document.
        await top();
        await page.getByRole('button', { name: 'Map', exact: true }).click();
        for (const [width, height] of [[768, 1024], [390, 844]]) {
            await page.setViewportSize({ width, height });
            await expect(page.locator('.memory-map-scroll')).toBeVisible();
            await checkControlHeights();
            assert(await page.evaluate(() => document.documentElement.scrollWidth <= innerWidth + 1), 'Page overflow at ' + width);
        }
        await shot('06-memory-map-mobile');
        await page.setViewportSize({ width: 1440, height: 900 });
        await page.getByRole('button', { name: 'Show in timeline' }).click();
        await page.getByRole('button', { name: 'Focus FigVam' }).click();

        // Start the same local Qwen3 model only after replaying the published
        // archive. The Memory page itself does not need a model server.
        if (process.env.MEMORY_LLAMA_SERVER && process.env.MEMORY_LLAMA_MODEL) {
            model = spawn(process.env.MEMORY_LLAMA_SERVER, [
                '-m', process.env.MEMORY_LLAMA_MODEL, '--alias', 'qwen3-local', '--host', '127.0.0.1',
                '--port', '18120', '--api-key', 'local-test', '-t', '7', '-tb', '8', '-c', '8192', '-np', '1',
                '--jinja', '--reasoning', 'off', '--chat-template-kwargs', '{"enable_thinking":false}'
            ], { stdio: 'ignore' });
            for (let i = 0; i < 50; i++) {
                try { if ((await fetch('http://127.0.0.1:18120/health')).ok) break; } catch {}
                await new Promise(r => setTimeout(r, 1000));
            }
        }
        const original = page.getByRole('complementary', { name: 'Memory details' }).getByRole('link', { name: 'Open original' }).first();
        const href = await original.getAttribute('href');
        const source = new URL(href, base).searchParams.get('source').replaceAll('-', '');
        await original.click();
        await expect(page).toHaveURL(/\/chat\?open=.*&source=/);
        await expect(page.locator('#chat-message-' + source)).toBeVisible({ timeout: 60000 });
        if (model) await expect(page.locator('.chat-message--source')).toBeVisible({ timeout: 60000 });
        const sourceMessage = page.locator('#chat-message-' + source);
        const details = sourceMessage.locator('.todot-routing-details');
        await expect(details.locator('pre')).not.toBeVisible();
        await expect(sourceMessage.locator('.app-markdown')).not.toContainText(/\[(?:ToDot|Dot) task/);
        await details.locator('summary').click();
        await expect(details.locator('pre')).toContainText(/\[(?:ToDot|Dot) task/);
        await expect(details.locator('pre')).toBeVisible();
        await shot('08-routing-details-expanded');
        await details.locator('summary').click();
        await shot('07-open-original-fragment');

        // Shared management toolbars must use the same height as Memory.
        // Visit all existing CRUD list screens; the isolated app has no user data.
        const routes = ['agent-templates','workflow-definitions','scheduled-tasks','mcp-servers','llm-servers',
            'plugins','agent-skills-profiles','agent-mode-provider-profiles','sandbox-profiles',
            'todo-provider-profiles','file-access-provider-profiles','rag-provider-profiles','compaction-profiles'];
        for (const route of routes) {
            await page.goto(base + '/' + route);
            const toolbar = page.locator('.app-page-toolbar');
            await expect(toolbar).toBeVisible({ timeout: 30000 });
            const measured = await toolbar.evaluate(el => [...el.querySelectorAll('.mud-button-root,.mud-input.mud-input-outlined')]
                .filter(c => c.getBoundingClientRect().width > 0 && (!c.matches('.mud-button-root') || !c.closest('.mud-input')))
                .map(c => c.getBoundingClientRect().height));
            assert(measured.length && measured.every(h => Math.abs(h - 40) <= 1), route + ' inconsistent controls: ' + measured);
            console.log('CRUD toolbar', route, measured);
        }
        await page.goto(base + '/knowledge-stores');
        await page.getByRole('button', { name: 'New store' }).click();
        await expect(page.getByRole('button', { name: 'Upload files' })).toBeVisible();
        const knowledgeControls = await page.locator('.app-control-row').evaluateAll(rows => rows.flatMap(el =>
            [...el.querySelectorAll('.mud-button-root,.mud-input.mud-input-outlined')]
            .filter(c => c.getBoundingClientRect().width > 0 && (!c.matches('.mud-button-root') || !c.closest('.mud-input')))
            .map(c => c.getBoundingClientRect().height)));
        assert(knowledgeControls.length && knowledgeControls.every(h => Math.abs(h - 40) <= 1), 'Knowledge toolbar heights: ' + knowledgeControls);
        console.log('Knowledge toolbars', knowledgeControls);
        assert.deepEqual(errors, [], 'Browser page errors');
        console.log('PASS: empty, genuine pre-sleep transcript, published archive, map, connected timeline, mobile, and original source link.');
    } finally {
        if (model) model.kill();
        await context.close();
        await browser.close();
    }
})().catch(error => { console.error(error); process.exitCode = 1; });
