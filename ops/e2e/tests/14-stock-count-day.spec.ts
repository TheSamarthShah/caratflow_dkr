import { Counter, expect, test } from './support/fixtures';
import { Api, Tag } from './support/api';
import { field } from './support/screen';

/**
 * A stock count of one category (D20), by keyboard, in two windows: the manager and a cashier scan; the cashier's
 * connection drops for a scan, which waits and goes once it is back. Meanwhile another cashier sells a piece of the
 * category at the counter, and one piece is never scanned. The manager closes with F9, F9. The cashier never sees
 * how many pieces are expected or missing: not on the screen, not in any answer the browser gets.
 */
test('a count day: two windows, a piece sold meanwhile, one missing, a lost connection', async ({ desks }) => {
  const owner = await Api.owner();
  let pieces: Tag[];
  let category: string;
  try {
    await owner.cancelOpenCount('e2e: left open by an earlier run');
    await owner.ensureShopDetails();
    await owner.addRate('AU916', '7900', '7700');
    category = await owner.addCategory('Count test rings');
    pieces = [];
    for (const gross of ['2.100', '2.200', '2.300', '2.400']) {
      pieces.push(await owner.addTag({ category, purity: 'AU916', gross, makingPerGram: '450' }));
    }
  } finally {
    await owner.dispose();
  }
  const [byManager, byCashier, sold, missing] = pieces;

  // The manager starts a count of the category: Alt+N, the category's code, F9.
  const m = await desks('manager');
  await m.page.goto('/stock/counts');
  await expect(m.page.locator('[data-cf-action=newCount]')).toBeEnabled();
  await expect(m.page.locator('[data-cf-part=counts] [aria-busy=true]')).toHaveCount(0);
  await m.key('Alt+n');
  await expect(field(m.page, 'categoryId')).toBeFocused();
  await m.type(category);
  await m.key('Enter');
  await m.key('F9');
  await expect(m.page).toHaveURL(/\/stock\/count$/);
  const scanBox = (page: typeof m.page) => page.locator('[data-cf-field=scan]');
  await expect(scanBox(m.page)).toBeFocused();
  await expect(m.page.locator('[data-cf-field=progress]')).toContainText('4'); // 4 expected
  await m.watch.visit('count started');

  // The cashier opens the scanning screen in a window of their own.
  const k = await desks('cashier1');
  const seen: string[] = [];
  k.page.on('response', async (r) => {
    if (/\/api\/stock\/counts/.test(r.url())) seen.push(await r.text().catch(() => ''));
  });
  await k.page.goto('/stock/count');
  await expect(scanBox(k.page)).toBeFocused();

  // Scans: one each.
  const scan = async (desk: typeof m, tag: Tag) => {
    await desk.type(tag.tagNo);
    await desk.key('Enter');
    await expect(desk.page.locator('[data-cf-part=result] [data-cf-field=code]')).toHaveText(tag.tagNo);
  };
  await scan(m, byManager);

  // The cashier's connection drops: the scan waits, is not lost, and goes by itself once the connection is back.
  k.watch.expectNetworkFailure(/ERR_INTERNET_DISCONNECTED/);
  await k.context.setOffline(true);
  await k.type(byCashier.tagNo);
  await k.key('Enter');
  await expect(k.page.locator('[data-cf-field=offline]')).toBeVisible();
  await expect(k.page.locator('[data-cf-field=waiting]')).toContainText('1');
  await k.watch.visit('count scan waiting offline');
  await k.context.setOffline(false);
  await expect(k.page.locator('[data-cf-field=offline]')).toBeHidden({ timeout: 30_000 });
  await expect(k.page.locator('[data-cf-part=result] [data-cf-field=code]')).toHaveText(byCashier.tagNo);

  // Meanwhile a piece of the category is sold at another counter.
  const s = await desks('cashier2');
  const counter = new Counter(s);
  await counter.ready([sold.tagNo]);
  await counter.askPost();
  await counter.confirmPost();

  // The cashier sees what they scanned, never what is expected or missing, and can't close or cancel.
  await expect(k.page.locator('[data-cf-field=scanned]')).toBeVisible();
  await expect(k.page.locator('[data-cf-field=progress]')).toHaveCount(0);
  await expect(k.page.locator('[data-cf-action=end]')).toHaveCount(0);
  await expect(k.page.locator('[data-cf-action=cancelCount]')).toHaveCount(0);
  await k.watch.visit('count, cashier');

  // The manager closes: F9 shows the numbers, a fresh F9 closes.
  await m.key('F9');
  const panel = m.page.locator('[data-cf-part=end]');
  await expect(panel).toBeVisible();
  await expect(panel.locator('[data-cf-field=endNumbers]')).toBeVisible();
  await m.watch.visit('count close panel');
  await m.key('F9');
  await expect(m.page).toHaveURL(/\/stock\/counts\/\d+$/, { timeout: 30_000 });
  const id = Number(/\/stock\/counts\/(\d+)$/.exec(m.page.url())![1]);
  await expect(m.page.locator('[data-cf-field=status]')).not.toHaveText(/open/i);
  await m.watch.visit('count result');

  // What the server counted: two found, one gone (sold during the count), one missing.
  const api = await Api.owner();
  try {
    const count = await api.get<{ totals: { outcome: string; pieces: number }[] }>(`stock/counts/${id}`);
    const by = (o: string) => count.totals.filter((t) => t.outcome === o).reduce((n, t) => n + Number(t.pieces), 0);
    expect({ found: by('FOUND'), left: by('LEFT'), missing: by('MISSING'), toCheck: by('TO_CHECK'), unexpected: by('UNEXPECTED') })
      .toEqual({ found: 2, left: 1, missing: 1, toCheck: 0, unexpected: 0 });
    const missed = await api.post<{ code: string }[]>(`stock/counts/${id}/pieces`, { group: 'MISSING', page: { index: 0, size: 50 } });
    expect(missed.map((r) => r.code)).toEqual([missing.tagNo]);
  } finally {
    await api.dispose();
  }

  // Nothing the cashier's browser got told how many pieces were expected or missing.
  expect(seen.length, 'the cashier screen talked to the count API').toBeGreaterThan(0);
  for (const body of seen) expect(body).not.toContain('MISSING');
});
