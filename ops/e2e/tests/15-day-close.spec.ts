import { randomUUID } from 'node:crypto';
import { Api } from './support/api';
import { Counter, Desk, expect, readStrip, test } from './support/fixtures';
import { Dec, dec, inr, parseInr } from './support/money';
import { switchTo } from './support/language';
import { field } from './support/screen';
import { billIdOf, prepare } from './support/setup';

/**
 * A day close (D21) in the browser. The cashier records the opening money, sells for cash and by UPI, the owner voids a
 * cash bill (the cash goes back), the cashier records a small expense, the owner pays a supplier in cash (D27): the cashier is told how
 * many such payments there were, never whom or how much. The count is blind: no expected amount before the
 * count is sent. The cashier counts ₹500 too much first, then right; the owner sees both counts and closes the day.
 * After the closing a cash bill and an entry still go in: the entry is marked "After the closing" on the closed day.
 *
 * Not tested: the bill after the closing turning up as late cash on the NEXT closing. That count is tomorrow's, and the
 * stack runs on the real clock (TimeProvider.System); CashDayTests covers it with a fake clock.
 *
 * The owner closes the day in Hindi (D9, spec 145 voids in Hindi before): the checks here read data-cf-field markers and
 * amounts, not words, so they hold in any language. Back in English before "After the closing" is read.
 *
 * Runs after every other spec (one worker, file order) and closes today: a later spec would see today closed.
 */
const SCALE = 1_000_000n;
const today = () => new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' }).format(new Date());

/** A cash entry on Cash in and out: kind (its label), amount, note; F9 saves. */
async function entry(d: Desk, kind: string, amount: string, note?: string) {
  const p = d.page;
  const rows = p.locator('[data-cf-part=entries] tbody tr');
  // The list loads after the page: wait for its rows or its "none today" line before counting.
  await expect(rows.first().or(p.getByText('No cash entries today.'))).toBeVisible();
  const before = await rows.count();
  await field(p, 'choice').click();
  await p.getByRole('option', { name: kind }).click();
  await field(p, 'amount').click();
  await d.retype(amount);
  if (note) {
    await field(p, 'note').click();
    await d.retype(note);
  }
  await d.key('F9');
  await expect(rows).toHaveCount(before + 1);
}

/** A count of `amount` on Close the day: ₹500 notes and the rest in coins; F9 sends. Returns the server's answer. */
async function count(d: Desk, amount: Dec) {
  const p = d.page;
  const notes = amount / (500n * SCALE);
  const coins = amount - notes * 500n * SCALE;
  await expect(field(p, 'notes500')).toBeVisible();
  await expect(p.locator('[data-cf-field="cash.expected"]'), 'blind: nothing expected before the count').toHaveCount(0);
  await field(p, 'notes500').click();
  await d.retype(notes.toString());
  await field(p, 'coins').click();
  await d.retype(inr(coins));
  await d.key('F9');
  const amountOf = async (f: string) => parseInr((await p.locator(`[data-cf-field="cash.${f}"] td`).innerText()).replace(/^\+/, '')); // a difference shows its sign: +500.00
  await expect(p.locator('[data-cf-field="cash.expected"]')).toBeVisible();
  return { expected: await amountOf('expected'), counted: await amountOf('counted'), difference: await amountOf('difference') };
}

test('a day close: opening money, cash and UPI bills, a void, an expense; counted wrong, then right; closed by the owner', async ({ desks }) => {
  const [cashPiece, upiPiece, voidPiece, latePiece] = await prepare('7900', ['1.111', '1.222', '1.333', '1.444']);
  const office = await desks('manager');
  const owner = await desks('owner');
  const k = await desks('cashier1');

  // What the drawer holds from the bills of today before this spec (the earlier specs sold too), as the manager sees it.
  const start = await readStrip(office);
  const before = (start.received.CASH ?? 0n) - (start.refunded.CASH ?? 0n);

  // Opening money (until the branch's first closing).
  await k.page.goto('/cash/entries');
  await entry(k, 'Opening money (first day only)', '2000');

  // A cash bill, a UPI bill, a cash bill the owner voids.
  const c = new Counter(k);
  const cashNet = await c.ready([cashPiece.tagNo]);
  await c.askPost();
  await c.confirmPost();

  await c.openNew();
  await c.scan(upiPiece.tagNo);
  await k.key('Alt+5');
  const pay = k.page.locator('[data-cf-part=payments]');
  await expect(pay.locator('td.is-active')).toBeVisible();
  await k.key('F2');
  const modeBox = pay.locator('mat-select[data-cf-input]');
  await expect(modeBox).toBeFocused();
  await k.key('ArrowDown');
  await k.key('ArrowDown');
  await expect(modeBox).toContainText('UPI');
  await k.key('Enter');
  // Wait for each step to land before the next key, as in spec 12: a key typed while the cell changes can go elsewhere.
  await expect(pay.locator('tbody tr').first()).toContainText('UPI');
  await k.key('F8');
  await expect(k.page.locator('[data-cf-field=paid]')).toHaveText((await c.net.innerText()).replace('₹', '').trim());
  await k.type('UPI99887');
  await k.key('Enter');
  await expect(pay.locator('tbody tr').first()).toContainText('UPI99887');
  await k.key('Enter');
  await expect(c.postButton).toBeFocused();
  await c.askPost();
  await c.confirmPost();

  await c.ready([voidPiece.tagNo]);
  await c.askPost();
  await c.confirmPost();
  const voidId = billIdOf(k.page);
  const oc = new Counter(owner);
  await oc.openBill(voidId);
  await oc.voidByKeys('Customer changed her mind');

  // A small expense.
  await k.page.goto('/cash/entries');
  await entry(k, 'Small expense', '150', 'Tea for the staff');

  // Cash to a supplier, through the API (its screens are spec 18): 4,000 paid, and 700 paid and taken back.
  const supplierName = `Drawer ${Date.now().toString(36).toUpperCase()}`;
  const api = await Api.owner();
  try {
    const code = supplierName.replace(' ', '').toUpperCase();
    await api.post('parties/save', { add: [{ partyCode: code, name: supplierName, isCustomer: false, isSupplier: true, isActive: true }], update: [], delete: [] });
    const { id: supplierId } = await api.lookupOne('party.supplier', code);
    const payCash = (amount: string, cashDayTotal: string | null = null) => api.post<{ payment: { id: number } }>('purchases/payments',
      { saveKey: randomUUID(), supplierId, mode: 'CASH', amount, bills: [], advance: amount, cashDayTotal });
    await payCash('4000.00');
    const wrongOne = await payCash('700.00');
    await api.post(`purchases/payments/${wrongOne.payment.id}/correct`, { saveKey: randomUUID(), note: 'Typed twice' });
  } finally {
    await api.dispose();
  }

  // Expected = opening + cash on bills − cash given back + other in − out − cash to suppliers. The voided bill's cash came in and went back.
  const expected = dec('2000') + before + cashNet - dec('150') - dec('4000');

  // The cashier counts: ₹500 too much first (a reason would be needed), then right.
  await k.page.goto('/cash/close');
  const told = k.page.locator('[data-cf-field="cash.suppliers"]');
  await expect(told).toContainText('so far: 2. Taken back: 1.');
  await expect(told).not.toContainText('4,000');
  await expect(k.page.locator('body')).not.toContainText(supplierName);
  const wrong = await count(k, expected + dec('500'));
  expect(wrong).toEqual({ expected, counted: expected + dec('500'), difference: dec('500') });
  await expect(k.page.locator('[data-cf-field="cash.reasonNeeded"]')).toBeVisible();
  await expect(k.page.locator('[data-cf-field="cash.suppliersOut"]')).toContainText('4,700.00');
  await k.watch.visit('day close: counted wrong');
  await k.key('Alt+n');
  const right = await count(k, expected);
  expect(right).toEqual({ expected, counted: expected, difference: 0n });
  await expect(k.page.locator('[data-cf-field="cash.firstDifference"]')).toContainText('500.00');
  await k.watch.visit('day close: counted right');

  // The owner sees the latest count with the first one's difference, and closes (F9), in Hindi.
  await switchTo(owner, 'hi');
  await owner.page.goto('/cash/close');
  await expect(owner.page.locator('[data-cf-field="cash.difference"]')).toBeVisible();
  await expect(owner.page.locator('[data-cf-field="cash.firstDifference"]')).toContainText('500.00');
  await owner.watch.visit('day close: owner before closing');
  await owner.key('F9');
  await expect(owner.page.locator('[data-cf-field="cash.closed"]')).toBeVisible({ timeout: 30_000 });

  // The closed day: both counts, the closing, the entries.
  await owner.page.goto(`/cash/days/${today()}`);
  const counts = owner.page.locator('[data-cf-field="day.counts"] tbody tr');
  await expect(counts).toHaveCount(2);
  await expect(counts.nth(0)).toContainText(inr(expected + dec('500')));
  await expect(counts.nth(1)).toContainText(inr(expected));
  await expect(owner.page.locator('[data-cf-field="day.closing"]')).toBeVisible();
  await owner.watch.visit('closed day');
  await switchTo(owner, 'en');

  // After the closing: a cash bill still posts, and an entry still goes in, marked "After the closing".
  await c.ready([latePiece.tagNo]);
  await c.askPost();
  await c.confirmPost();
  await k.page.goto('/cash/entries');
  await entry(k, 'Money added (from the safe, change)', '300', 'Change from the bank');
  await expect(k.page.locator('[data-cf-field="entries.notice"]')).toContainText('The day is closed already');
  await k.page.goto('/cash/close');
  await expect(k.page.locator('[data-cf-field="cash.closed"]')).toBeVisible();
  await owner.page.reload();
  const late = owner.page.locator('[data-cf-field="day.entries"] tbody tr', { hasText: 'Change from the bank' });
  await expect(late).toContainText('After the closing');
  await expect(owner.page.locator('[data-cf-field="day.counts"] tbody tr')).toHaveCount(2); // the closed day stays as it was
});
