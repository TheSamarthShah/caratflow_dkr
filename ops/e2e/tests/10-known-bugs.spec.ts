import { Counter, expect, openBillsList, test } from './support/fixtures';
import { field } from './support/screen';
import { prepare } from './support/setup';

/**
 * Small app bugs found while building these tests, one test each: they were marked as expected failures (knownBug())
 * until fixed on fixes-1. Each states what should happen. A new one starts with knownBug() again (support/fixtures.ts).
 */

test('a piece saved without HUID: the warning is in words, not the raw key HUID_MISSING', async ({ desks }) => {
  // The warning comes as a bare code; its text is BOTH-scoped (seed 036), so the browser has it (ClientTextTests).
  await prepare('7900', []);
  const d = await desks('owner');
  const p = d.page;
  await d.go('New tag', /\/stock\/tag\/new$/);
  await expect(field(p, 'categoryId')).toBeFocused();
  await d.type('RING');
  await d.key('Enter');
  await expect(field(p, 'purityId')).toBeFocused();
  await d.type('AU916');
  await d.key('Enter');
  await expect(field(p, 'grossWt')).toBeFocused();
  await d.type('1.111');
  await d.key('Enter');
  await d.key('Enter');
  await expect(field(p, 'makingValue')).toHaveValue(/^450/);
  await d.key('Enter');
  await d.key('Enter');
  await d.type('5000');
  await d.key('Control+s');
  const warning = p.locator('[data-cf-field=warning]');
  await expect(warning).toBeVisible();
  await expect(warning).not.toContainText('HUID_MISSING');
  await d.watch.visit('tag saved without HUID');
});

test('a cashier looking at a piece sees its status in words, not the raw IN_STOCK', async ({ desks }) => {
  // Was a known bug: the Status field showed the stored code. It is a read-only select now, shown by its text.
  const [tag] = await prepare('7900', ['1.234']);
  const d = await desks('cashier1');
  await d.page.goto(`/stock/tag/${tag.id}`);
  const status = d.page.locator('.cf-field[data-cf-field=status]');
  await expect(status).toContainText('In stock');
  await expect(status).not.toContainText('IN_STOCK');
  await d.watch.visit('tag status in words');
});

test('a posted bill opened from the bills list by Enter has the cursor on the bill', async ({ desks }) => {
  // Was a known bug: opening a stored POSTED bill focused the scan box, which a posted bill doesn't have (cursor on BODY).
  const [tag] = await prepare('7900', ['1.357']);
  const d = await desks('cashier1');
  const p = d.page;
  const c = new Counter(d); // a bill of its own, so the list is never empty
  await c.ready([tag.tagNo]);
  await c.askPost();
  await c.confirmPost();
  await openBillsList(d, true);
  await expect(p.locator('[data-cf-part=bills] td.cdk-column-invoiceNo').first()).toBeVisible();
  await p.locator('[data-cf-part=bills] td.cdk-column-invoiceNo').first().focus();
  await d.key('Enter');
  await expect(p).toHaveURL(/\/sales\/bill\/\d+$/);
  await expect(p.locator('[data-cf-field=postedStatus]')).toBeVisible();
  await expect(p.locator('[data-cf-part=posted]')).toBeVisible();
  await expect(p.locator('[data-cf-part=totals][aria-busy=true]')).toHaveCount(0);
  // Settled; read once (a poll would accept a moment in between).
  expect(await d.focused(), 'the cursor on the bill, not BODY').not.toBe('BODY');
});

test('after saving a daily rate the cursor is back where the next rate is typed', async ({ desks }) => {
  // Was a known bug: rates are add-only, and after Ctrl+S the saved rate stayed on screen read-only with the cursor on
  // BODY. A shop types 22K, 18K and silver one after the other every morning: after each Save the next new rate opens.
  const d = await desks('owner');
  const p = d.page;
  await d.go('Daily rates', /\/s\/rate$/);
  for (const [purity, sell, buy, shown] of [
    ['AU916', '7900', '7700', /AU916 7,900\.0000/],
    ['AU750', '6500', '6300', /AU750 6,500\.0000/],
    ['AG925', '95', '90', /AG925 95\.0000/],
  ] as const) {
    // Read once the screen has settled (a poll would also accept a moment in between).
    await expect(field(p, 'purityId')).toBeFocused();
    await d.type(purity);
    await d.key('Enter');
    await expect(field(p, 'effectiveFrom')).toBeFocused();
    await d.key('Enter'); // date part → time part
    await d.key('Enter');
    await expect(field(p, 'sellRatePerGram')).toBeFocused();
    await d.type(sell);
    await d.key('Enter');
    await d.type(buy);
    await d.key('Enter');
    await d.key('Control+s');
    await expect(p.getByRole('row', { name: shown }).first()).toBeVisible();
    await expect(field(p, 'purityId')).toHaveValue('');
    await expect(field(p, 'purityId'), `after ${purity}: the cursor on the next rate's purity`).toBeFocused();
  }
});

test('bills list: F6 goes from the filters to the list and back', async ({ desks }) => {
  const [tag] = await prepare('7900', ['1.468']);
  const d = await desks('cashier1');
  const p = d.page;
  const c = new Counter(d); // a bill of its own, so the list is never empty
  await c.ready([tag.tagNo]);
  await c.askPost();
  await c.confirmPost();
  await openBillsList(d, true);
  await expect(p.locator('[data-cf-part=bills] td.cdk-column-invoiceNo').first()).toBeVisible();
  const part = () => p.evaluate(() => document.activeElement?.closest('[data-cf-part]')?.getAttribute('data-cf-part') ?? 'BODY');
  await expect.poll(part).toBe('filters');
  await d.key('F6');
  await expect.poll(part).toBe('bills');
  await d.key('F6');
  await expect.poll(part).toBe('filters');
});

for (const [screen, url] of [['users', '/s/user'], ['branches', '/s/branch']] as const) {
  test(`a cashier who opens ${screen} by its address is told it is not allowed, not "fix these before saving"`, async ({ desks }) => {
    const d = await desks('cashier1');
    await d.page.goto(url);
    const banner = d.page.locator('[data-cf-field=loadError]');
    await expect(banner).toContainText(/not allow/i);
    await expect(d.page.locator('cf-error-summary')).toHaveCount(0);
    await d.watch.visit(`${screen} refused`);
  });
}
