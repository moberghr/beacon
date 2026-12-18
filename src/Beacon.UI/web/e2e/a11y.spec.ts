import AxeBuilder from '@axe-core/playwright';
import { expect, test, type Page } from '@playwright/test';

const pages = [
  'home',
  'control-tower',
  'data-sources',
  'data-sources/1',
  'projects',
  'projects/1',
  'projects/new',
  'queries',
  'queries/1',
  'subscriptions',
  'notifications',
  'tasks',
  'mcp-audit',
  'mcp-overview',
  'mcp-settings',
  'glossary',
  'approvals',
  'users',
  'embeds',
  'security-audit',
  'execution-log',
  'admin-settings',
  'settings',
  'about',
  'login',
  'setup',
];
const themes = ['light', 'dark'] as const;

/**
 * Known gap, not yet fixed: the closed SearchPicker button is named by its label alone ("Folder"), so the value it
 * shows is not part of its name (WCAG 2.5.3). Naming it "Folder: All folders" changes the name every caller and test
 * finds it by, so it is its own change. Everything else that fails this rule fails the run.
 */
const KNOWN_GAP = {
  rule: 'label-content-name-mismatch',
  html: /^<button type="button" aria-label="[^"]*" aria-haspopup="listbox"/,
};

/** Rule ids and the elements they fail on, short enough to read in a failed run. */
async function violations(page: Page) {
  const results = await new AxeBuilder({ page }).withTags(['wcag2a', 'wcag2aa', 'wcag21a', 'wcag21aa']).analyze();
  return results.violations
    .filter(violation => violation.impact === 'serious' || violation.impact === 'critical')
    .map(violation => ({
      id: violation.id,
      nodes: violation.nodes.filter(node => !(violation.id === KNOWN_GAP.rule && KNOWN_GAP.html.test(node.html))),
    }))
    .filter(violation => violation.nodes.length > 0)
    .map(violation => `${violation.id}: ${violation.nodes.map(node => node.target.join(' ')).join(' | ')}`);
}

for (const theme of themes) {
  test.describe(`${theme} theme`, () => {
    test.beforeEach(async ({ page }) => {
      await page.addInitScript(value => window.localStorage.setItem('beacon.theme', value), theme);
    });

    for (const path of pages) {
      test(`${path} has no serious accessibility violation`, async ({ page }) => {
        await page.goto(path);
        await expect(page.locator('h1').first()).toBeVisible();
        // Lists show a skeleton first: scan what the user ends up with.
        await expect(page.locator('[aria-busy="true"]')).toHaveCount(0);
        expect(await violations(page)).toEqual([]);
      });
    }

    test('an open dialog has no serious accessibility violation', async ({ page }) => {
      await page.goto('queries');
      const row = page
        .getByRole('row')
        .filter({ has: page.getByTitle('Move to folder') })
        .first();
      await row.hover();
      await row.getByTitle('Move to folder').click();
      await expect(page.getByRole('dialog', { name: 'Move query to folder' })).toBeVisible();
      expect(await violations(page)).toEqual([]);
    });

    test('the open command palette has no serious accessibility violation', async ({ page }) => {
      await page.goto('queries');
      await expect(page.locator('h1').first()).toBeVisible();
      await page.keyboard.press('Control+k');
      await expect(page.getByRole('dialog', { name: 'Search or jump to' })).toBeVisible();
      expect(await violations(page)).toEqual([]);
    });
  });
}
