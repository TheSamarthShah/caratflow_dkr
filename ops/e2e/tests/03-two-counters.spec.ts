import { Counter, expect, expectStrip, Ledger, readStrip, test } from './support/fixtures';
import { billsWithTag, prepare } from './support/setup';
import { dec } from './support/money';

/**
 * Two counters (two browser windows, own sign-ins) at the same moment: the same piece posted twice, the same bill voided
 * twice. Exactly one wins; the other window says so; the money adds up once.
 */
test.describe.configure({ mode: 'serial' });

test('two counters post the same piece at the same moment: one bill, the other told the piece is gone', async ({ desks }) => {
  const [tag] = await prepare('7400', ['4.444']);
  const manager = await desks('manager');
  const before = await readStrip(manager);

  const c1 = new Counter(await desks('cashier1'));
  const c2 = new Counter(await desks('cashier2'));
  const net1 = await c1.ready([tag.tagNo]);
  const net2 = await c2.ready([tag.tagNo]);
  expect(net1).toBe(net2);
  await c1.askPost();
  await c2.askPost();

  // The second F9 on both counters at once.
  await Promise.all([c1.desk.key('F9'), c2.desk.key('F9')]);
  const won = await Promise.race([
    c1.posted.waitFor({ timeout: 30_000 }).then(() => 1),
    c2.posted.waitFor({ timeout: 30_000 }).then(() => 2),
  ]);
  const [winner, loser] = won === 1 ? [c1, c2] : [c2, c1];
  await winner.waitPosted();
  await winner.desk.watch.visit('race winner', { focus: winner.posted });

  // The other counter: no posted bill, the line marked unavailable with "remove unavailable" (Alt+X) offered.
  await expect(loser.page.locator('[data-cf-action=removeUnavailable]')).toBeVisible({ timeout: 30_000 });
  await expect(loser.posted).toBeHidden();
  await loser.desk.watch.visit('race loser');

  const bills = await billsWithTag(tag.tagNo);
  expect(bills.map((b) => b.status), 'one bill for the piece').toEqual(['POSTED']);

  const l = new Ledger();
  l.sale(net1, { CASH: net1 });
  expectStrip(before, await readStrip(manager), l);
});

test('two windows void the same bill: one void, one refund, the other window told not to pay again', async ({ desks }) => {
  const [tag] = await prepare('7400', ['5.050']);
  const manager = await desks('manager');
  const before = await readStrip(manager);

  const c1 = new Counter(await desks('cashier1'));
  const net = await c1.ready([tag.tagNo]);
  await c1.askPost();
  await c1.confirmPost();
  const id = /\/sales\/bill\/(\d+)/.exec(c1.page.url())![1];

  // The same bill open in a second window (the other cashier), both void panels filled in.
  const c2 = new Counter(await desks('cashier2'));
  await c2.openBill(id);
  for (const [c, reason] of [[c1, 'Customer changed mind'], [c2, 'Wrong piece billed']] as const) {
    await c.desk.key('F4');
    await expect(c.page.locator('[data-cf-part=void] [id$="-reason-input"]')).toBeFocused();
    await c.desk.type(reason);
  }
  // F4 again on both at once (the void's second F4 arms on key-up: both keys were let go after the first F4).
  await Promise.all([c1.desk.key('F4'), c2.desk.key('F4')]);

  const statusOf = (c: Counter) => c.page.locator('[data-cf-field=postedStatus]');
  const stop = (c: Counter) => c.page.locator('[data-cf-field=voidStop]');
  await expect.poll(async () => {
    const v1 = /Void/.test(await statusOf(c1).innerText()) && !(await stop(c1).isVisible());
    const v2 = /Void/.test(await statusOf(c2).innerText()) && !(await stop(c2).isVisible());
    const s1 = await stop(c1).isVisible();
    const s2 = await stop(c2).isVisible();
    return (v1 && s2) || (v2 && s1);
  }, { message: 'one window voided, the other shows the "already voided" stop', timeout: 30_000 }).toBe(true);
  const loser = (await stop(c1).isVisible()) ? c1 : c2;
  await loser.desk.watch.visit('void race loser');

  const bills = await billsWithTag(tag.tagNo);
  expect(bills.map((b) => b.status)).toEqual(['VOID']);

  const l = new Ledger();
  l.sale(net, { CASH: net });
  l.void(net, { CASH: net });
  const after = await readStrip(manager);
  expectStrip(before, after, l);
  expect(after.refunded.CASH! - (before.refunded.CASH ?? dec('0')), 'refunded once').toBe(net);
});
