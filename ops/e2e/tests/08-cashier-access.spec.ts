import { expect, test } from './support/fixtures';
import { prepare } from './support/setup';

/**
 * A cashier types the address of a manager's screen. The screen may open read-only or refuse, but the cost price of a
 * piece must never reach the cashier's browser: not on a screen, not in any answer the API sends it.
 */
test('cashier opening manager screens by address never gets the cost price', async ({ desks }) => {
  const [tag] = await prepare('7800', ['2.020']);
  const d = await desks('cashier1');
  const p = d.page;

  // Every JSON answer the cashier's browser receives, checked for a cost key with a value.
  const leaks: string[] = [];
  p.on('response', async (res) => {
    if (!res.url().includes('/api/') || !(res.headers()['content-type'] ?? '').includes('json')) return;
    const text = await res.text().catch(() => '');
    const m = /"(cost[A-Za-z]*)"\s*:\s*(?!null)[^,}\]]+/i.exec(text);
    if (m) leaks.push(`${res.url()} → ${m[0]}`);
  });

  // [address, name, the cashier may save here]. Parties: a cashier adds customers, so only the cost question applies.
  const screens: [string, string, boolean][] = [
    ['/stock', 'stock list', false], [`/stock/tag/${tag.id}`, 'tag', false], ['/stock/tag/new', 'new tag', false],
    ['/s/rate', 'rates', false], ['/s/user', 'users', false], ['/s/branch', 'branches', false], ['/s/party', 'parties', true],
    ['/s/change-history', 'change history', false],
  ];
  for (const [url, name, maySave] of screens) {
    await p.goto(url);
    await p.waitForLoadState('networkidle');
    await expect(p.locator('[data-cf-field=updating], .cf-loading, mat-progress-bar').filter({ visible: true })).toHaveCount(0);
    // IN_STOCK: a known bug of its own (10-known-bugs), not this test's question.
    await d.watch.visit(`cashier ${name}`, { allowKeys: /^IN_STOCK$/ });
    // No cost on the page: no field, no column, no value.
    await expect(p.locator('[data-cf-field=costAmount], [id$="-costAmount-input"], .cdk-column-costAmount')).toHaveCount(0);
    expect(await p.locator('body').innerText(), `${name}: no "Cost" caption`).not.toMatch(/\bcost\b/i);
    // Nothing a cashier can save on these screens.
    if (!maySave) await expect(p.locator('[data-cf-action=save]:enabled'), `${name}: no save for a cashier`).toHaveCount(0);
  }
  expect(leaks, 'cost values sent to the cashier').toEqual([]);
});
