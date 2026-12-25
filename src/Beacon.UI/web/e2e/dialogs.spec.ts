import { expect, test, type Locator, type Page } from '@playwright/test';

test.use({ viewport: { width: 1280, height: 800 } });

async function openQueries(page: Page) {
  await page.goto('queries');
  await expect(page.getByRole('heading', { level: 1, name: 'Queries' })).toBeVisible();
}

/** The row's "Move to folder" button shows on hover. */
async function openMoveDialog(page: Page): Promise<{ dialog: Locator; opener: Locator }> {
  const row = page
    .getByRole('row')
    .filter({ has: page.getByTitle('Move to folder') })
    .first();
  await row.hover();
  const opener = row.getByTitle('Move to folder');
  await opener.click();
  const dialog = page.getByRole('dialog', { name: 'Move query to folder' });
  await expect(dialog).toBeVisible();
  return { dialog, opener };
}

const isModal = (dialog: Locator) => dialog.evaluate(element => element.matches('dialog:modal'));

test.describe('dialog', () => {
  test('is a native modal: focus stays inside it and the page behind takes no click', async ({ page }) => {
    await openQueries(page);
    const { dialog } = await openMoveDialog(page);
    expect(await isModal(dialog)).toBe(true);

    for (let press = 0; press < 12; press += 1) {
      await page.keyboard.press('Tab');
      const inside = await dialog.evaluate(element => element.contains(document.activeElement));
      // Between the dialog's last and first stop, focus passes the browser's own controls (the page's body).
      const onBody = await page.evaluate(() => document.activeElement === document.body);
      expect(inside || onBody).toBe(true);
    }

    // The page behind is inert: a click that would open a page does nothing.
    const newQuery = page.getByRole('link', { name: 'New query' });
    await expect(newQuery).toBeVisible();
    const box = (await newQuery.boundingBox())!;
    const hit = await page.evaluate(
      ([x, y]) => document.elementFromPoint(x, y)?.closest('a, dialog')?.tagName,
      [box.x + box.width / 2, box.y + box.height / 2],
    );
    // What a press at the link's place reaches is the dialog's backdrop, never the link.
    expect(hit).toBe('DIALOG');
    await expect(page).toHaveURL(/\/queries$/);
  });

  test('closes on Escape and returns focus to the button that opened it', async ({ page }) => {
    await openQueries(page);
    const { dialog, opener } = await openMoveDialog(page);

    await page.keyboard.press('Escape');
    await expect(dialog).toBeHidden();
    await expect(opener).toBeFocused();
  });

  test('a row action is reached and shown by the keyboard alone, and gets focus back', async ({ page }) => {
    await openQueries(page);
    // No hover: the pointer rests on the page title.
    await page.getByRole('heading', { level: 1, name: 'Queries' }).hover();
    const opener = page
      .getByRole('row')
      .filter({ has: page.getByTitle('Move to folder') })
      .first()
      .getByTitle('Move to folder');
    const opacity = () => opener.evaluate(element => getComputedStyle(element.parentElement!).opacity);

    expect(await opacity()).toBe('0');
    await opener.focus();
    await expect(opener).toBeFocused();
    // Reduced motion gives every element a 0.01 ms transition: until the next frame the old value is still read.
    await expect.poll(opacity).toBe('1');

    await page.keyboard.press('Enter');
    const dialog = page.getByRole('dialog', { name: 'Move query to folder' });
    await expect(dialog).toBeVisible();
    await page.keyboard.press('Escape');
    await expect(dialog).toBeHidden();
    await expect(opener).toBeFocused();
  });

  test('closes on a press on the backdrop, not on a press inside', async ({ page }) => {
    await openQueries(page);
    const { dialog } = await openMoveDialog(page);

    await dialog.getByText('Demo', { exact: false }).first().click();
    await expect(dialog).toBeVisible();

    await page.mouse.click(20, 780);
    await expect(dialog).toBeHidden();
  });

  test('does not lock the page with overflow: hidden', async ({ page }) => {
    await openQueries(page);
    await openMoveDialog(page);
    expect(await page.evaluate(() => getComputedStyle(document.body).overflow)).not.toBe('hidden');
  });

  test('shows a picker’s list above the dialog, and Escape closes the list before the dialog', async ({ page }) => {
    await openQueries(page);
    const { dialog } = await openMoveDialog(page);

    await dialog
      .getByRole('button', { name: /folder/i })
      .first()
      .click();
    const list = dialog.getByRole('listbox');
    await expect(list.getByRole('option').first()).toBeVisible();

    // Under its field, as wide, and not cut off by the dialog: every option can take a click.
    const field = await dialog.getByRole('combobox').boundingBox();
    const box = await list.boundingBox();
    expect(field).not.toBeNull();
    expect(box).not.toBeNull();
    expect(Math.abs(box!.x - field!.x)).toBeLessThanOrEqual(1);
    expect(Math.abs(box!.width - field!.width)).toBeLessThanOrEqual(1);
    expect(box!.y).toBeGreaterThanOrEqual(field!.y + field!.height);
    const last = list.getByRole('option').last();
    const lastBox = await last.boundingBox();
    const onTop = await page.evaluate(([x, y]) => document.elementFromPoint(x, y)?.closest('[role="option"]') != null, [
      lastBox!.x + lastBox!.width / 2,
      lastBox!.y + lastBox!.height / 2,
    ] as const);
    expect(onTop).toBe(true);

    await page.keyboard.press('Escape');
    await expect(list).toBeHidden();
    await expect(dialog).toBeVisible();

    await page.keyboard.press('Escape');
    await expect(dialog).toBeHidden();
  });

  test('keeps a toast readable and usable while the dialog is open', async ({ page }) => {
    await openQueries(page);
    // The mocked API has no realtime hub, which the app reports in a toast.
    const toast = page.locator('[data-sonner-toast]').filter({ hasText: 'Realtime updates unavailable' });
    await expect(toast).toBeVisible();

    const { dialog } = await openMoveDialog(page);
    await expect(toast).toBeVisible();
    expect(await toast.evaluate(element => element.closest('dialog:modal') != null)).toBe(true);

    // On top of the backdrop and able to take the pointer: what is under its centre is the toast itself.
    const box = await toast.boundingBox();
    const hit = await page.evaluate(
      ([x, y]) => document.elementFromPoint(x, y)?.closest('[data-sonner-toast]') != null,
      [box!.x + box!.width / 2, box!.y + box!.height / 2] as const,
    );
    expect(hit).toBe(true);

    // A press on the toast is not a press outside the dialog.
    await toast.click();
    await expect(dialog).toBeVisible();

    await page.keyboard.press('Escape');
    await expect(dialog).toBeHidden();
    await expect(toast).toBeVisible();
    expect(await toast.evaluate(element => element.closest('dialog') == null)).toBe(true);
  });
});

test.describe('command palette', () => {
  test('opens on Ctrl+K as a modal, keeps focus in its field and closes on Escape', async ({ page }) => {
    await openQueries(page);
    await page.keyboard.press('Control+k');
    const palette = page.getByRole('dialog', { name: 'Search or jump to' });
    await expect(palette).toBeVisible();
    expect(await isModal(palette)).toBe(true);

    const field = palette.getByRole('combobox');
    await expect(field).toBeFocused();
    await page.keyboard.press('Tab');
    await expect(field).toBeFocused();

    await page.keyboard.press('Escape');
    await expect(palette).toBeHidden();
  });

  test('opens a page chosen with the keyboard', async ({ page }) => {
    await openQueries(page);
    await page.keyboard.press('Control+k');
    const palette = page.getByRole('dialog', { name: 'Search or jump to' });
    await palette.getByRole('combobox').fill('about');
    await expect(palette.getByRole('option', { name: /About/ })).toHaveAttribute('aria-selected', 'true');
    await page.keyboard.press('Enter');

    await expect(palette).toBeHidden();
    await expect(page).toHaveURL(/\/about$/);
  });

  test('closes on a press on the backdrop', async ({ page }) => {
    await openQueries(page);
    await page.keyboard.press('Control+k');
    const palette = page.getByRole('dialog', { name: 'Search or jump to' });
    await expect(palette).toBeVisible();

    await page.mouse.click(20, 780);
    await expect(palette).toBeHidden();
  });

  test('above an open dialog, Escape closes only the palette', async ({ page }) => {
    await openQueries(page);
    const { dialog } = await openMoveDialog(page);
    await page.keyboard.press('Control+k');
    const palette = page.getByRole('dialog', { name: 'Search or jump to' });
    await expect(palette).toBeVisible();

    await page.keyboard.press('Escape');
    await expect(palette).toBeHidden();
    await expect(dialog).toBeVisible();
  });
});
