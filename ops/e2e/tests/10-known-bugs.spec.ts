import { Counter, expect, knownBug, test, readStrip } from './support/fixtures';
import { field } from './support/screen';
import { prepare } from './support/setup';

/**
 * Small app bugs found while building these tests, one test each, marked as expected failures (test.fail). Each states
 * what SHOULD happen. When the bug is fixed the test turns red ("expected to fail but passed"): then remove knownBug().
 */

test('a piece saved without HUID: the warning is in words, not the raw key HUID_MISSING', async ({ desks }) => {
  // KNOWN BUG (low): the server's warning code HUID_MISSING is a server-side text (seed 019); the tag screen resolves it
  // against the client's static texts, which don't have it, and shows the bare key.
  const reached = knownBug('tag saved without HUID shows the raw key HUID_MISSING');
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
  reached();
  await expect(warning).not.toContainText('HUID_MISSING');
  await d.watch.visit('tag saved without HUID');
});

test('a cashier looking at a piece sees its status in words, not the raw IN_STOCK', async ({ desks }) => {
  // KNOWN BUG (low): the tag screen (read-only for a cashier) shows the Status field's stored code; the badge above it
  // says "IN STOCK".
  const reached = knownBug('tag screen shows status as raw IN_STOCK');
  const [tag] = await prepare('7900', ['1.234']);
  const d = await desks('cashier1');
  await d.page.goto(`/stock/tag/${tag.id}`);
  const status = d.page.getByRole('textbox', { name: 'Status', exact: true });
  await expect(status).toBeVisible();
  reached();
  await expect(status).not.toHaveValue('IN_STOCK');
});

test('a posted bill opened from the bills list by Enter has the cursor on the bill', async ({ desks }) => {
  // KNOWN BUG (low): opening a stored POSTED bill focuses the scan box, which a posted bill doesn't have: the cursor is
  // nowhere (BODY), so F4/Ctrl+P work but Tab starts from the top of the page.
  const reached = knownBug('posted bill opened from the list leaves the cursor on BODY');
  const [tag] = await prepare('7900', ['1.357']);
  const d = await desks('cashier1');
  const p = d.page;
  const c = new Counter(d); // a bill of its own, so the list is never empty
  await c.ready([tag.tagNo]);
  await c.askPost();
  await c.confirmPost();
  await readStrip(d, true);
  await expect(p.locator('[data-cf-part=bills] td.cdk-column-invoiceNo').first()).toBeVisible();
  await p.locator('[data-cf-part=bills] td.cdk-column-invoiceNo').first().focus();
  await d.key('Enter');
  await expect(p).toHaveURL(/\/sales\/bill\/\d+$/);
  await expect(p.locator('[data-cf-field=postedStatus]')).toBeVisible();
  await expect(p.locator('[data-cf-part=posted]')).toBeVisible();
  await expect(p.locator('[data-cf-part=totals][aria-busy=true]')).toHaveCount(0);
  // Settled; read once (a poll would accept a moment in between).
  reached();
  expect(await d.focused(), 'the cursor on the bill, not BODY').not.toBe('BODY');
});

test('after saving a daily rate the cursor is back where the next rate is typed', async ({ desks }) => {
  // KNOWN BUG (low): rates are add-only; after Ctrl+S the screen switches the new rate to read-only and the cursor ends
  // on BODY. A shop types 22K, 18K and silver one after the other every morning.
  const reached = knownBug('after saving a rate the cursor is on BODY');
  const d = await desks('owner');
  const p = d.page;
  await d.go('Daily rates', /\/s\/rate$/);
  await expect(field(p, 'purityId')).toBeFocused();
  await d.type('AU916');
  await d.key('Enter');
  await expect(field(p, 'effectiveFrom')).toBeFocused();
  await d.key('Enter'); // date part → time part
  await d.key('Enter');
  await expect(field(p, 'sellRatePerGram')).toBeFocused();
  await d.type('7900');
  await d.key('Enter');
  await d.type('7700');
  await d.key('Enter');
  await d.key('Control+s');
  await expect(p.getByRole('row', { name: /AU916 7,900\.0000/ }).first()).toBeVisible();
  // Settled: the saved rate is shown read-only (add-only master) and Save is off. Only then: where is the cursor?
  // (A poll also accepted a field that has the cursor only for a moment during the switch: that made this test pass in
  // 1 of 3 full runs. Read once, after settling, it shows BODY every time.)
  await expect(p.locator('[data-cf-action=save]:enabled')).toHaveCount(0);
  await expect(p.getByText(/^view$/i)).toBeVisible(); // the VIEW badge
  reached();
  expect(await d.focused(), 'the cursor in a field, not BODY').not.toBe('BODY');
});
