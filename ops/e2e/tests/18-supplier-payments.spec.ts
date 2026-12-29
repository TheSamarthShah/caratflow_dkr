import { randomUUID } from 'node:crypto';
import { expect, test } from './support/fixtures';
import { Api } from './support/api';
import { printByKeys } from './support/print';
import { field } from './support/screen';

/**
 * Paying a supplier by keyboard (D27, step 2), from the bill to the closed day: part of a bill in cash (above ₹10,000: a warning, not a
 * refusal), the voucher printed twice, the rest from the list of what is due by a post-dated cheque, both in the payments list, the
 * cash payment taken back, the bill open again, and the closed day with both rows. A cashier finds no such page.
 *
 * Runs after spec 15, which closed today, so the cash here is marked "After the closing". Run alone, the owner first closes the
 * empty day through the API. A payment BEFORE the count, and what the cashier is told about it, is in spec 15.
 */
const day = (plus: number) => new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' }).format(new Date(Date.now() + plus * 86_400_000));
const typed = (iso: string) => iso.split('-').reverse().join('');
const shown = (iso: string) => iso.split('-').reverse().join('/');

test('a supplier is paid: part in cash, the rest by cheque, the cash taken back, and the closed day', async ({ desks }) => {
  const id = Date.now().toString(36).toUpperCase();
  const supplier = `PAY${id}`;
  const payBy = day(5);
  const owner = await Api.owner();
  let billId = 0;
  try {
    await owner.ensureShopDetails();
    const category = await owner.lookupOne('inventory.category', await owner.addCategory(`Chain ${id}`));
    const purity = await owner.lookupOne('purity', 'AU916', { metalType: 'GOLD' });
    await owner.post('parties/save', { add: [{ partyCode: supplier, name: `Paid ${id}`, isCustomer: false, isSupplier: true, isActive: true }], update: [], delete: [] });
    const party = await owner.lookupOne('party.supplier', supplier);
    // The bill by keyboard is spec 17; here it only has to be there.
    const saved = await owner.post('purchases', {
      saveKey: randomUUID(),
      header: { supplierId: party.id, supplierBillNo: `P-${id}`, supplierBillDate: day(0), payBy },
      lines: { add: [{ categoryId: category.id, purityId: purity.id, pieces: 1, grossWt: '3.000', stoneWt: '0', chargedPercent: '100', ratePerGram: '10000', amount: '30000.00' }], update: [], delete: [] },
      totals: { otherAmount: '0', gstAmount: '0', roundOff: '0', totalAmount: '30000.00' },
    });
    billId = saved.detail.bill.id;
    const state = await owner.get<any>('cash/day');
    if (!state.closed) {
      const count = { day: day(0), notes500: 0, notes200: 0, notes100: 0, notes50: 0, notes20: 0, notes10: 0, coins: '0', cardSlip: '0', upiSlip: '0' };
      const first = await owner.post<any>('cash/counts', { ...count, countKey: randomUUID() });
      await owner.post('cash/closings', { closeKey: randomUUID(), countId: first.count.id, reason: 'Browser test run alone', toBank: '0', byOwner: '0' });
    }
  } finally {
    await owner.dispose();
  }

  // From the bill: Alt+P, the whole bill is suggested; ₹12,000 in cash is typed over it.
  const d = await desks('manager');
  const p = d.page;
  await p.goto(`/purchases/${billId}`);
  await expect(p.locator('[data-cf-action=pay]')).toBeVisible();
  await d.key('Alt+P');
  await expect(p).toHaveURL(/\/purchases\/pay\?/);
  await expect(field(p, 'amount')).toBeFocused();
  await expect(field(p, 'amount')).toHaveValue('30000');
  await d.retype('12000');
  await d.key('Enter');
  const mode = p.locator('mat-select[data-cf-input]').first();
  await expect(mode).toBeFocused();
  await d.type('Cash');
  await expect(mode).toContainText('Cash');
  await expect(p.locator('[data-cf-field="payment.cash"]')).toContainText('12,000.00');
  await d.watch.visit('paying a supplier in cash');
  await d.key('F9');
  const ask = p.locator('[data-cf-part=confirmPayment]');
  await expect(ask).toBeFocused();
  await expect(ask).toContainText('12,000.00');
  await expect(ask.locator('[data-cf-field="payment.askWarning"]')).toHaveCount(1);
  await d.watch.visit('the question before saving');
  await d.key('Enter'); // a scanner's Enter saves nothing
  await expect(ask).toBeVisible();
  await d.key('F9');
  await expect(p).toHaveURL(/\/purchases\/payments\/\d+$/);
  const cashUrl = p.url();
  const cashNo = (await p.locator('[data-cf-field="payment.no"]').innerText()).trim();
  await expect(p.locator('[data-cf-field="payment.sign"]')).toContainText('Received Rs 12,000.00 in CASH');

  // The voucher: the first print is the original, the second says so.
  expect(await printByKeys(d, 'payment voucher, first print')).not.toContain('Reprint');
  const again = await printByKeys(d, 'payment voucher, reprint');
  expect(again).toContain('Reprint, copy 2');
  expect(again).toContain(cashNo);

  // The rest from what is due: Enter on its row, a cheque dated on the pay-by day.
  await d.go('What is due to suppliers', /\/purchases\/due$/);
  await field(p, 'text').click();
  await d.type(supplier);
  await d.key('F9');
  const due = p.locator('[data-cf-part=due] tbody tr');
  await expect(due).toHaveCount(1);
  await expect(due).toContainText('18,000.00');
  await expect(p.locator('[data-cf-field="due.SOON"]')).toContainText('18,000.00');
  await d.watch.visit('what is due to suppliers');
  await d.key('F6');
  await d.key('Enter');
  await expect(p).toHaveURL(/\/purchases\/pay\?/);
  await expect(field(p, 'amount')).toBeFocused();
  await expect(field(p, 'amount')).toHaveValue('18000');
  await d.key('Enter');
  await expect(mode).toBeFocused();
  await d.type('Cheque');
  await expect(mode).toContainText('Cheque');
  await d.key('Enter');
  await expect(field(p, 'reference')).toBeFocused();
  await d.type(`CH${id}`);
  await d.key('Enter');
  await expect(field(p, 'chequeDate')).toBeFocused();
  await d.type(typed(payBy)); // no Enter: F9 takes it along
  await d.key('F9');
  await expect(ask).toBeFocused();
  await expect(ask).toContainText(shown(payBy));
  await d.key('F9');
  await expect(p).toHaveURL(/\/purchases\/payments\/\d+$/);
  await expect(p.locator('[data-cf-field="payment.sign"]')).toContainText('by CHEQUE');
  await expect(p.locator('[data-cf-field="payment.mode"]')).toContainText(shown(payBy));
  await d.watch.visit('a cheque voucher');

  // Both in the list that is compared with the bank statement.
  await d.go('Payments to suppliers', /\/purchases\/payments$/);
  const row = (text: string) => p.locator('tbody tr', { hasText: text });
  await expect(row(cashNo)).toContainText('12,000.00');
  await expect(row(`CH${id}`)).toContainText(shown(payBy));
  await d.watch.visit('payments to suppliers');

  // The cash never reached the supplier: taken back with a reason, and the bill is open again.
  await p.goto(cashUrl);
  await expect(p.locator('[data-cf-action=takeBack]')).toBeVisible();
  await d.key('Alt+X');
  await expect(field(p, 'note')).toBeFocused();
  await d.type('Supplier did not come');
  await d.key('F9');
  await expect(p.locator('[data-cf-field="payment.corrects"]')).toContainText(cashNo);
  const backNo = (await p.locator('[data-cf-field="payment.no"]').innerText()).trim();
  await d.key('Alt+U');
  await expect(p.locator('[data-cf-field="supplier.balance"]')).toContainText('12,000.00');
  await d.watch.visit("the supplier's account after a payment was taken back");

  // The closed day: the payment and its correction, by number, never by name; the cheque is not the drawer's business.
  await p.goto(`/cash/days/${day(0)}`);
  await expect(p.locator('[data-cf-field="day.closing"]')).toBeVisible();
  const cash = p.locator('[data-cf-field="day.suppliers"] tbody tr');
  await expect(cash.filter({ hasText: cashNo }).first()).toContainText('After the closing');
  await expect(cash.filter({ hasText: backNo })).toContainText('After the closing');
  await expect(p.locator('[data-cf-part=paper]')).not.toContainText(`Paid ${id}`);
  await d.watch.visit('the closed day with cash to a supplier');

  // A cashier who types the addresses is told that there are no such pages.
  const c = await desks('cashier1');
  for (const url of [cashUrl, '/purchases/due', '/purchases/pay', '/purchases/payments']) {
    await c.page.goto(url);
    await expect(c.page.locator('[data-cf-part=notFound]')).toBeVisible();
  }
});
