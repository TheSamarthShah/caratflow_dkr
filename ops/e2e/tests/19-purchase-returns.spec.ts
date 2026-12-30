import { randomUUID } from 'node:crypto';
import { expect, test } from './support/fixtures';
import { Api } from './support/api';
import { printByKeys } from './support/print';
import { field } from './support/screen';

/**
 * Goods go back to a supplier by keyboard (D27, step 3), from the bill to the closed day: two rings without a tag and a tagged one, all
 * weighed, the supplier gives less for one of them; the paper printed twice; the list that waits for the supplier's credit note, the
 * note entered with another GST than ours; the bill whose pieces are all explained; part of the money back in cash, on the closed day.
 * A second return is taken back, and its piece is in stock again. A cashier finds no such page.
 *
 * Runs after spec 15, which closed today, so the cash here is marked "After the closing". Run alone, the owner first closes the empty day.
 *
 * The bill: 3 rings, 30.000 g, goods 2,82,000.00 + hallmarking 300.00 + GST 8,469.00 = 2,90,769.00, paid in full by UPI. When all pieces
 * are back their share of the GST is 8,460.00: the 9.00 on the hallmarking stays with the bill, and is never spread over the pieces.
 */
const today = () => new Intl.DateTimeFormat('en-CA', { timeZone: 'Asia/Kolkata' }).format(new Date());
const typed = (iso: string) => iso.split('-').reverse().join('');

test('pieces go back to a supplier: the paper, the credit note, money back and the closed day', async ({ desks }) => {
  test.setTimeout(180_000);
  const id = Date.now().toString(36).toUpperCase();
  const supplier = `RET${id}`;
  const owner = await Api.owner();
  let billId = 0;
  let tagNo = '';
  let looseTag = '';
  try {
    await owner.ensureShopDetails();
    const code = await owner.addCategory(`Ring ${id}`);
    const category = await owner.lookupOne('inventory.category', code);
    const purity = await owner.lookupOne('purity', 'AU916', { metalType: 'GOLD' });
    await owner.post('parties/save', { add: [{ partyCode: supplier, name: `Returned ${id}`, gstin: '24ABCDE1234F1Z5', isCustomer: false, isSupplier: true, isActive: true }], update: [], delete: [] });
    const party = await owner.lookupOne('party.supplier', supplier);
    // The bill and the tag by keyboard are spec 17; here they only have to be there.
    const saved = await owner.post('purchases', {
      saveKey: randomUUID(),
      header: { supplierId: party.id, supplierBillNo: `R-${id}`, supplierBillDate: today() },
      lines: { add: [{ categoryId: category.id, purityId: purity.id, pieces: 3, grossWt: '30.000', stoneWt: '0', chargedPercent: '94', ratePerGram: '10000', amount: '282000.00' }], update: [], delete: [] },
      totals: { otherAmount: '300.00', gstAmount: '8469.00', roundOff: '0', totalAmount: '290769.00' },
    });
    billId = saved.detail.bill.id;
    const tag = (purchaseLineId: number | null) => owner.post<{ tag: { tagNo: string } }>('stock/tags/save', {
      header: {
        id: null, rowVersion: null, categoryId: category.id, purityId: purity.id, grossWt: '10.000', makingType: 'PER_GRAM', makingValue: '450', supplierId: party.id,
        costAmount: purchaseLineId ? null : '95000.00', receivedOn: today(), purchaseLineId, saveKey: randomUUID(),
      },
      stones: { add: [], update: [], delete: [] }, huids: { add: [], update: [], delete: [] },
    });
    tagNo = (await tag(saved.detail.lines[0].id)).tag.tagNo;
    looseTag = (await tag(null)).tag.tagNo; // this supplier's, without a bill
    const debt = (await owner.get<any>(`purchases/accounts/${party.id}`)).open[0];
    await owner.post('purchases/payments', {
      saveKey: randomUUID(), supplierId: party.id, mode: 'UPI', amount: '290769.00', reference: `UPI${id}`, bills: [{ entryId: debt.entryId, amount: '290769.00', due: '290769.00' }],
      advance: '0', cashDayTotal: null,
    });
    const state = await owner.get<any>('cash/day');
    if (!state.closed) {
      const count = { day: today(), notes500: 0, notes200: 0, notes100: 0, notes50: 0, notes20: 0, notes10: 0, coins: '0', cardSlip: '0', upiSlip: '0' };
      const first = await owner.post<any>('cash/counts', { ...count, countKey: randomUUID() });
      await owner.post('cash/closings', { closeKey: randomUUID(), countId: first.count.id, reason: 'Browser test run alone', toBank: '0', byOwner: '0' });
    }
  } finally {
    await owner.dispose();
  }

  // From the bill: Alt+G, and the cursor is on the line with the pieces that never got a tag. Enter takes both.
  const d = await desks('manager');
  const p = d.page;
  await p.goto(`/purchases/${billId}`);
  await expect(p.locator('[data-cf-action=goodsBack]')).toBeVisible();
  await d.key('Alt+G');
  await expect(p).toHaveURL(/\/purchases\/return\?/);
  const lines = p.locator('[data-cf-part=returnable]');
  await expect(lines.locator('tbody tr').first()).toContainText(`R-${id}`);
  await expect(lines.locator('td.is-active')).toBeVisible();
  await d.key('Enter');
  const rows = p.locator('[data-cf-part=rows]');
  const at = (f: string) => expect(rows.locator(`td.is-active[data-cf-field="${f}"]`)).toBeVisible();
  await at('pieces');
  await d.key('ArrowRight'); // both of them
  await at('grossWt');
  await d.type('20');
  await d.key('Enter');

  // The tagged one is scanned, but it came to the scales 0.200 g lighter, and the supplier gives 93,000 for what cost 94,000: one reason.
  await d.key('F8'); // at once, before the grid has moved on to the stones
  const scan = p.locator('#return-scan');
  await expect(scan).toBeFocused();
  await d.type('NOSUCHTAG');
  await d.key('Enter');
  await expect(p.locator('[data-cf-field="return.refused"]')).toContainText('NOSUCHTAG');
  await d.type(tagNo);
  await d.key('Enter');
  await expect(rows.locator('tbody tr', { hasText: tagNo })).toBeVisible();
  await expect(scan).toBeFocused();
  await d.key('Enter'); // the empty box: on to the scales
  await at('grossWt');
  await d.type('9.8');
  await d.key('Enter');
  await at('goodsAmount');
  await expect(rows.locator('tbody tr', { hasText: tagNo })).toContainText('94,000.00');
  await d.type('93000');
  await d.key('Enter');
  await at('gstAmount');
  await d.key('ArrowRight');
  await at('reason');
  await d.type('Clasp was cut off to show it');
  await d.key('Enter');
  const total = p.locator('[data-cf-part=rows] [data-cf-field="return.total"]');
  await expect(total).toContainText('2,89,430.00'); // 1,88,000 + 5,640 + 93,000 + 2,790: less for the goods, less GST
  await expect(p.locator('[data-cf-field="return.loss"]')).toContainText('1,030.00');
  await d.watch.visit('a return with a weighed tag and two pieces without one');

  // The first F9 only asks; Enter (a scanner) does nothing; a fresh F9 saves.
  await d.key('F9');
  const ask = p.locator('[data-cf-part=confirmReturn]');
  await expect(ask).toBeFocused();
  await expect(ask).toContainText('2,89,430.00');
  await expect(ask).toContainText('9.800');
  await d.watch.visit('the question before a return is saved');
  await d.key('Enter');
  await expect(ask).toBeVisible();
  await d.key('F9');
  await expect(p).toHaveURL(/\/purchases\/returns\/\d+$/);
  const returnUrl = p.url();
  const no = (await p.locator('[data-cf-field="return.no"]').innerText()).trim();
  expect(no).toMatch(/^MAIN\/G\d{4}\/\d{6}$/);
  await expect(p.locator('[data-cf-field="return.sign"]')).toContainText('29.800');
  await expect(p.locator('[data-cf-field="return.waits"]')).toBeVisible();

  // The paper, twice. It never claims to be the GST credit note, and says nothing about the loss.
  const paper = await printByKeys(d, 'goods returned to supplier, first print');
  expect(paper).toContain('This is not a GST credit note');
  expect(paper).toContain(`R-${id}`);
  expect(paper).not.toContain('Reprint');
  expect(paper).not.toContain('Clasp was cut off');
  expect(await printByKeys(d, 'goods returned to supplier, reprint')).toContain('Reprint, copy 2');

  // It waits for the supplier's credit note. Found in the list, opened with Enter, and entered with another GST than ours.
  await d.go('Returns to suppliers', /\/purchases\/returns$/);
  const waiting = p.locator('[data-cf-part=returns] tbody tr', { hasText: no });
  await expect(waiting).toContainText('2,89,430.00');
  await d.watch.visit('returns that wait for a credit note');
  await p.goto(returnUrl);
  await expect(p.locator('[data-cf-action=note]')).toBeVisible();
  await d.key('Alt+C');
  await expect(field(p, 'noteNo')).toBeFocused();
  await d.type(`CN-${id}`);
  await d.key('Enter');
  await d.type(typed(today()));
  await d.key('Enter');
  await expect(field(p, 'taxableAmount')).toBeFocused();
  await d.retype('281000');
  await d.key('Enter');
  await expect(field(p, 'gstAmount')).toBeFocused();
  await d.retype('8400');
  await d.key('F9');
  await expect(p.locator('[data-cf-field="return.creditNote"]')).toContainText(`CN-${id}`);
  await expect(p.locator('[data-cf-field="return.noteDiffers"]')).toContainText('8,400.00');
  await expect(p.locator('[data-cf-field="return.waits"]')).toBeHidden();
  await d.watch.visit("a return with the supplier's credit note");

  // The bill explains every piece of it.
  await p.goto(`/purchases/${billId}`);
  await expect(p.locator('[data-cf-field="purchase.return"]')).toContainText(no);
  await expect(p.locator('[data-cf-field="purchase.explained"]')).toContainText('returned 3 + left 0 = 3 pcs');
  await d.watch.visit('a purchase bill whose pieces all went back');

  // The shop had paid: 2,89,430 is with the supplier now. 50,000 comes back in cash, from the account.
  await p.goto(returnUrl);
  await expect(p.locator('[data-cf-action=account]')).toBeVisible();
  await d.key('Alt+U');
  await expect(p.locator('[data-cf-field="supplier.balance"]')).toContainText('2,89,430.00');
  await d.watch.visit("the supplier's account after a return");
  await d.key('Alt+M');
  await expect(p).toHaveURL(/\/purchases\/money-back\?/);
  await expect(field(p, 'amount')).toBeFocused();
  await d.retype('50000');
  await d.key('Enter');
  const mode = p.locator('mat-select[data-cf-input]').first();
  await expect(mode).toBeFocused();
  await d.type('Cash');
  await expect(mode).toContainText('Cash');
  await d.key('F9');
  await expect(p.locator('[data-cf-part=confirmMoneyBack]')).toBeFocused();
  await expect(p.locator('[data-cf-field="moneyBack.ask"]')).toContainText('50,000.00');
  await d.watch.visit('the question before money back is saved');
  await d.key('F9');
  await expect(p).toHaveURL(/\/purchases\/money-back\/\d+$/);
  await expect(p.locator('[data-cf-field="moneyBack.after"]')).toContainText('2,39,430.00');
  await d.watch.visit('money back from a supplier');
  await p.goto(`/cash/days/${today()}`);
  const cash = p.locator('[data-cf-field="day.suppliers"] tbody tr', { hasText: '50,000.00' }).filter({ hasText: 'Money back' });
  await expect(cash.first()).toContainText('After the closing');
  await expect(p.locator('[data-cf-part=paper]')).not.toContainText(`Returned ${id}`);
  await d.watch.visit('the closed day with cash from a supplier');

  // A second return, of a piece without a bill, was a mistake: the amount is typed, then the whole return is taken back.
  await d.go('Return goods', /\/purchases\/return$/);
  await expect(scan).toBeFocused();
  await d.type(looseTag);
  await d.key('Enter');
  await expect(rows.locator('tbody tr', { hasText: looseTag })).toBeVisible();
  await d.key('Enter');
  await at('grossWt');
  await d.type('10');
  await d.key('Enter');
  await at('goodsAmount');
  await d.type('90000');
  await d.key('Enter');
  await at('gstAmount');
  await d.type('0');
  await d.key('F9'); // no Enter: F9 takes the typed 0 along
  await expect(ask).toBeFocused();
  await d.key('F9');
  await expect(p).toHaveURL(/\/purchases\/returns\/\d+$/);
  await expect(p.locator('[data-cf-action=takeBack]')).toBeVisible();
  const wrongNo = (await p.locator('[data-cf-field="return.no"]').innerText()).trim();
  await d.key('Alt+X');
  await expect(field(p, 'note')).toBeFocused();
  await d.type('Wrong ring from the tray');
  await d.key('F9');
  await expect(p.locator('[data-cf-field="return.corrects"]')).toContainText(wrongNo);
  await d.watch.visit('a return taken back');
  const again = await Api.owner();
  try {
    const list = await again.post<any>('purchases/returns/list', { show: 'WAITING' });
    expect(JSON.stringify(list)).not.toContain(wrongNo); // neither it nor its opposite waits for a note
    const piece = await again.post<any>('purchases/returns/tag', { tagNo: looseTag, supplierId: null });
    expect(piece.tagNo).toBe(looseTag); // in stock again: it could go back once more
  } finally {
    await again.dispose();
  }

  // A cashier who types the addresses is told that there are no such pages.
  const c = await desks('cashier1');
  for (const url of [returnUrl, '/purchases/return', '/purchases/returns', '/purchases/money-back']) {
    await c.page.goto(url);
    await expect(c.page.locator('[data-cf-part=notFound]')).toBeVisible();
  }
});
