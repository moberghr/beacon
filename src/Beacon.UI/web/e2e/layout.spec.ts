import { expect, test, type Page } from '@playwright/test';

/** One page of each layout kind: a dashboard, a list, a list with a side panel, a form, settings and a public page. */
const pages = ['home', 'data-sources', 'queries', 'projects/new', 'admin-settings', 'about', 'login'];
const widths = [
  { name: 'phone', width: 400 },
  { name: 'icon rail', width: 900 },
  { name: 'full sidebar', width: 1440 },
];

async function settled(page: Page, path: string) {
  await page.goto(path);
  await expect(page.locator('h1').first()).toBeVisible();
}

for (const { name, width } of widths) {
  test.describe(`at ${width}px (${name})`, () => {
    test.use({ viewport: { width, height: 900 } });

    for (const path of pages) {
      test(`${path} fits the window without sideways scrolling`, async ({ page }) => {
        await settled(page, path);
        const overflow = await page.evaluate(
          () => document.documentElement.scrollWidth - document.documentElement.clientWidth,
        );
        expect(overflow).toBeLessThanOrEqual(0);
      });
    }
  });
}

test.describe('navigation at each width', () => {
  test('a phone has the menu in a drawer: it opens over an inert page and Escape closes it', async ({ page }) => {
    await page.setViewportSize({ width: 400, height: 900 });
    await settled(page, 'queries');
    const menuButton = page.getByRole('button', { name: 'Open menu' });
    await expect(menuButton).toBeVisible();
    await expect(page.getByRole('link', { name: 'Data Sources' })).toBeHidden();

    await menuButton.click();
    const drawer = page.getByRole('dialog', { name: 'Menu' });
    await expect(drawer.getByRole('link', { name: 'Data Sources' })).toBeVisible();
    await expect(page.getByRole('main')).toHaveAttribute('inert', '');

    await page.keyboard.press('Escape');
    await expect(page.getByRole('link', { name: 'Data Sources' })).toBeHidden();
    await expect(page.getByRole('main')).not.toHaveAttribute('inert', '');
    await expect(menuButton).toBeFocused();
  });

  test('the drawer closes when a page is chosen', async ({ page }) => {
    await page.setViewportSize({ width: 400, height: 900 });
    await settled(page, 'queries');
    await page.getByRole('button', { name: 'Open menu' }).click();
    await page.getByRole('dialog', { name: 'Menu' }).getByRole('link', { name: 'Data Sources' }).click();

    await expect(page).toHaveURL(/\/data-sources$/);
    await expect(page.getByRole('heading', { level: 1, name: 'Data Sources' })).toBeVisible();
    await expect(page.getByRole('main')).not.toHaveAttribute('inert', '');
  });

  test('a tablet has an icon rail and a desktop the full sidebar, both without the menu button', async ({ page }) => {
    await page.setViewportSize({ width: 900, height: 900 });
    await settled(page, 'queries');
    await expect(page.getByRole('button', { name: 'Open menu' })).toBeHidden();
    const rail = await page.locator('#app-sidebar').boundingBox();
    expect(rail!.width).toBeLessThan(80);

    await page.setViewportSize({ width: 1440, height: 900 });
    await expect(page.getByRole('button', { name: 'Open menu' })).toBeHidden();
    await expect(async () => {
      const sidebar = await page.locator('#app-sidebar').boundingBox();
      expect(sidebar!.width).toBeGreaterThan(200);
    }).toPass();
  });
});
