import { Counter, expect, expectStrip, Ledger, readStrip, test } from './support/fixtures';
import { billIdOf, prepare } from './support/setup';
import { Api } from './support/api';
import { expectedBill, inr } from './support/money';

/**
 * The rate changes between hold and post: the held bill must not post at the old price without the cashier seeing the
 * new one, and what posts is the new price, to the paisa.
 */
test('rate changes between hold and post: the new price is shown, accepted and posted', async ({ desks }) => {
  const OLD = '7600';
  const NEW = '7650';
  const [tag] = await prepare(OLD, ['3.333']);
  const manager = await desks('manager');
  const before = await readStrip(manager);

  const c = new Counter(await desks('cashier1'));
  const p = c.page;
  await c.ready([tag.tagNo]);
  const oldNet = await c.netPayable();
  expect(oldNet).toBe(expectedBill([tag], OLD).net);
  await c.desk.key('F10'); // hold
  await expect(p).toHaveURL(/\/sales\/bill\/\d+$/);
  const id = billIdOf(p);

  const owner = await Api.owner();
  await owner.addRate('AU916', NEW, '7450');
  await owner.dispose();

  // Post as held: F9 F9. The open bill still shows the price it was held at (the confirm panel too); the server checks
  // the price at posting and refuses a changed one.
  await c.askPost();
  await expect(c.prompt).toContainText(inr(oldNet));
  await c.desk.key('F9');
  await expect(p.locator('[data-cf-field=priceChanged]')).toBeVisible({ timeout: 30_000 });
  await expect(c.posted).toBeHidden();
  await c.desk.watch.visit('price changed');

  await c.desk.key('Alt+A');
  await expect(p.locator('[data-cf-field=priceChanged]')).toBeHidden();
  const newNet = await c.netPayable();
  expect(newNet, 'the new price').toBe(expectedBill([tag], NEW).net);
  expect(newNet).not.toBe(oldNet);

  // The payment was for the old price: pay what is due now, then post.
  await c.desk.key('F8');
  await expect(p.locator('[id$="-cashReceived-input"]').first()).toBeFocused();
  await expect(p.locator('[data-cf-field=paid]')).toHaveText(inr(newNet));
  await c.desk.key('Enter');
  await expect(c.postButton).toBeFocused();
  await c.askPost();
  await c.confirmPost();
  expect(billIdOf(p)).toBe(id);

  const owner2 = await Api.owner();
  const bill = await owner2.get<{ status: string; totals: { netPayable: number } }>(`sales/invoices/${id}`);
  await owner2.dispose();
  expect(bill.status).toBe('POSTED');

  const l = new Ledger();
  l.sale(newNet, { CASH: newNet });
  expectStrip(before, await readStrip(manager), l);
});
