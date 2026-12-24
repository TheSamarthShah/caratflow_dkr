import { Route } from '@playwright/test';
import { Counter, expect, expectStrip, Ledger, readStrip, test } from './support/fixtures';
import { billsWithTag, draftsWithTag, prepare } from './support/setup';

/**
 * The answer to save, post and void is lost once: the request reaches the server and is done there, but the counter never
 * hears back (a Wi-Fi drop at the worst moment). The counter must end with one bill and one refund, not two.
 *
 * How: the browser's request goes on to the server (route.fetch: the server commits), then the browser is told the
 * connection failed (route.abort). Only the first request of each kind; the next ones pass untouched.
 */
test('answers to save, post and void lost once: one bill, one refund', async ({ desks }) => {
  const [tag] = await prepare('7500', ['6.060']);
  const manager = await desks('manager');
  const before = await readStrip(manager);

  const c = new Counter(await desks('cashier1'));
  const p = c.page;
  c.desk.watch.expectNetworkFailure(/net::ERR_FAILED/);
  const lost: string[] = [];
  const loseOnce = (kind: string) => async (route: Route) => {
    if (lost.includes(kind)) return route.continue();
    lost.push(kind);
    await route.fetch(); // the server does it
    await route.abort('failed'); // the counter never hears
  };
  await p.route(/\/api\/sales\/invoices\/save$/, loseOnce('save'));
  await p.route(/\/api\/sales\/invoices\/\d+\/post$/, loseOnce('post'));
  await p.route(/\/api\/sales\/invoices\/\d+\/void$/, loseOnce('void'));

  const net = await c.ready([tag.tagNo]);
  await c.askPost();
  await c.desk.key('F9');
  // Whatever the counter does about it (its own tries, or a "no answer" banner with Alt+R), it must end posted once.
  await expect(c.posted.or(p.locator('[data-cf-field=unknown]')).first()).toBeVisible({ timeout: 30_000 });
  for (let i = 0; i < 3 && !(await c.posted.isVisible()); i++) {
    await c.desk.watch.visit(`no answer ${i + 1}`);
    await expect(p.locator('[data-cf-action=retry]')).toBeVisible();
    await c.desk.key('Alt+R');
    // After a repeated save the confirm panel is closed: posting is the cashier's next F9 F9.
    await expect(c.posted.or(p.locator('[data-cf-field=unknown]')).or(c.postButton).first()).toBeVisible({ timeout: 30_000 });
    if (!(await c.posted.isVisible()) && !(await p.locator('[data-cf-field=unknown]').isVisible())) {
      await c.askPost();
      await c.desk.key('F9');
      await expect(c.posted.or(p.locator('[data-cf-field=unknown]')).first()).toBeVisible({ timeout: 30_000 });
    }
  }
  await c.waitPosted();
  expect(lost).toEqual(['save', 'post']);

  await c.desk.key('F4');
  await expect(p.locator('[data-cf-part=void] [id$="-reason-input"]')).toBeFocused();
  await c.desk.type('Answer lost test');
  await c.desk.key('F4');
  await expect(p.locator('[data-cf-field=postedStatus]').filter({ hasText: /Void/ }).or(p.locator('[data-cf-field=unknown]')).first())
    .toBeVisible({ timeout: 30_000 });
  if (await p.locator('[data-cf-field=unknown]').isVisible()) {
    await c.desk.watch.visit('void no answer');
    await c.desk.key('Alt+R');
  }
  await c.waitVoided();
  expect(lost).toEqual(['save', 'post', 'void']);
  await expect(p.locator('[data-cf-field=voidStop]')).toBeHidden();

  // One bill, VOID; no stray held draft with the piece; the piece back in stock.
  expect((await billsWithTag(tag.tagNo)).map((b) => b.status)).toEqual(['VOID']);
  expect(await draftsWithTag(tag.id)).toEqual([]);

  const l = new Ledger();
  l.sale(net, { CASH: net });
  l.void(net, { CASH: net });
  expectStrip(before, await readStrip(manager), l);
});
