import { Dialog } from '@playwright/test';
import { Counter, expect, expectStrip, Ledger, readStrip, test } from './support/fixtures';
import { draftsWithTag, prepare, billsWithTag } from './support/setup';

/**
 * A half-made bill (a piece scanned, nothing saved) and the browser: Back, reload, closing the tab. The cashier is asked
 * before the bill is thrown away; once thrown away it leaves nothing behind: the piece is free for the next bill.
 */
test('browser Back, reload and closing the tab with a half-made bill: asked first, nothing left behind', async ({ desks }) => {
  const [tag] = await prepare('7800', ['3.030']);
  const manager = await desks('manager');
  const before = await readStrip(manager);

  const c = new Counter(await desks('cashier1'));
  const p = c.page;
  // From the home screen to the bill by the menu (inside the app, as a cashier does), so Back returns to home.
  await expect(p.locator('a.home__card').first()).toBeVisible();
  await c.desk.go('Bill', /\/sales\/bill\/new$/);
  await expect(c.scanBox).toBeFocused();
  await c.scan(tag.tagNo);

  // Back: the "discard?" question, the cursor on "keep editing"; Enter keeps the bill. (The browser's Back button:
  // Alt+Left is a shortcut of the browser's own window, which Playwright's keyboard doesn't reach.)
  void p.goBack().catch(() => undefined);
  const keep = p.locator('[data-cf-action=confirmCancel]');
  await expect(keep).toBeFocused();
  await c.desk.watch.visit('back: discard?', { focus: keep });
  await c.desk.key('Enter');
  await expect(keep).toBeHidden();
  await expect(p).toHaveURL(/\/sales\/bill\/new$/);
  await expect(c.lineRow(tag.tagNo)).toBeVisible();

  // Reload (F5): the browser's own "leave site?" question; staying keeps the bill.
  const dialogs: string[] = [];
  const answer = (accept: boolean) => (d: Dialog) => { dialogs.push(d.type()); void (accept ? d.accept() : d.dismiss()); };
  p.once('dialog', answer(false));
  void p.evaluate(() => location.reload()).catch(() => undefined);
  await expect.poll(() => dialogs).toEqual(['beforeunload']);
  await expect(c.lineRow(tag.tagNo)).toBeVisible();
  await expect(p).toHaveURL(/\/sales\/bill\/new$/);

  // Closing the tab: asked again; staying keeps it, then closing for real.
  p.once('dialog', answer(false));
  await p.close({ runBeforeUnload: true });
  await expect.poll(() => dialogs).toEqual(['beforeunload', 'beforeunload']);
  expect(p.isClosed()).toBe(false);
  await expect(c.lineRow(tag.tagNo)).toBeVisible();
  p.once('dialog', answer(true));
  await p.close({ runBeforeUnload: true });
  await expect.poll(() => p.isClosed()).toBe(true);
  expect(dialogs).toEqual(['beforeunload', 'beforeunload', 'beforeunload']);

  // Nothing left behind: no held draft, no bill; the piece sells on the next counter.
  expect(await draftsWithTag(tag.id)).toEqual([]);
  expect(await billsWithTag(tag.tagNo)).toEqual([]);
  const c2 = new Counter(await desks('cashier2'));
  const net = await c2.ready([tag.tagNo]);
  await c2.askPost();
  await c2.confirmPost();

  const l = new Ledger();
  l.sale(net, { CASH: net });
  expectStrip(before, await readStrip(manager), l);
});
