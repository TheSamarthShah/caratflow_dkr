import { Counter, expect, expectCashHidden, expectStrip, Ledger, readStrip, test } from './support/fixtures';
import { Api } from './support/api';
import { dec } from './support/money';
import { field } from './support/screen';
import { billIdOf, prepare } from './support/setup';

/**
 * A bill that takes old gold and is paid by card, by keyboard: the old gold is valued at the fine gold's buy rate
 * (D18), what is left is paid by card with its slip number, and the server stores what the screen showed.
 */
const REFINER = `RF${Date.now().toString(36).toUpperCase()}`;

test('a bill with old gold taken in and the rest paid by card', async ({ desks }) => {
  const [tag] = await prepare('7900', ['5.000']);
  // Old gold is valued at the fine reference purity's (AU999) buy rate: a rate of this spec's own.
  const owner = await Api.owner();
  try {
    await owner.addRate('AU999', '8600', '8400');
    // Who melts it at the end of this spec.
    await owner.post('parties/save', { add: [{ partyCode: REFINER, name: `Refinery ${REFINER}`, isCustomer: false, isSupplier: true, isActive: true }], update: [], delete: [] });
  } finally {
    await owner.dispose();
  }

  const d = await desks('cashier1');
  const p = d.page;
  // The drawer strip is read by the manager in a window of their own: the cashier may not see the day's cash (D21).
  const office = await desks('manager');
  const before = await readStrip(office);
  const c = new Counter(d);
  await c.openNew();
  await c.scan(tag.tagNo);
  const sale = await c.netPayable();

  // Alt+4 opens the old-gold part on its blank line. Typing starts a cell, Enter takes it and moves right.
  await d.key('Alt+4');
  const gold = p.locator('[data-cf-part=oldGold]');
  // Each key waits until the cursor is on the cell it is meant for: Enter moves on only once the cell is taken.
  const at = (f: string) => expect(gold.locator(`td.is-active[data-cf-field="${f}"]`)).toBeFocused();
  await at('description');
  await d.type('Old chain');
  await d.key('Enter');
  await at('metalType');
  await d.key('ArrowRight'); // metal: gold by default
  await at('grossWt');
  await d.type('2.000');
  await d.key('Enter');
  await at('lessWt');
  await d.key('ArrowRight'); // less weight: none
  await at('touchPercent');
  await d.type('91.6');
  await d.key('Enter');
  await c.priced();
  const goldRow = gold.locator('tbody tr', { hasText: 'Old chain' });
  await expect(goldRow).toContainText('1.832'); // fine: 2.000 g × 91.6 %
  await expect(goldRow).toContainText('15,388.80'); // 1.832 g × ₹8,400
  const net = await c.netPayable();
  // The old gold comes off the bill (net payable may also round off: the server's totals are checked after posting).
  expect(sale - net > dec('15388') && sale - net < dec('15389.80'), 'the old gold comes off the bill').toBe(true);
  await d.watch.visit('bill with old gold');

  // Alt+5: the payment line. Its mode starts as cash and is changed to card. F8 puts what is due on it and the cursor
  // goes to its slip number.
  await d.key('Alt+5');
  const pay = p.locator('[data-cf-part=payments]');
  await expect(pay.locator('td.is-active')).toBeVisible();
  // F2 starts the cell (Enter on the blank last line's first cell would leave the grid). Its select editor loads lazily,
  // so wait until it has the cursor before choosing (keys typed while it loads can land elsewhere). ↓ on the closed
  // select is the next mode, card; Enter takes it.
  await d.key('F2');
  const modeBox = pay.locator('mat-select[data-cf-input]');
  await expect(modeBox).toBeFocused();
  await d.key('ArrowDown');
  await expect(modeBox).toContainText('Card');
  await d.key('Enter');
  await expect(pay.locator('tbody tr').first()).toContainText('Card');
  await d.key('F8');
  await expect(p.locator('[data-cf-field=paid]')).toHaveText((await c.net.innerText()).replace('₹', '').trim());
  await d.type('SLIP4821');
  await d.key('Enter');
  await expect(pay.locator('tbody tr').first()).toContainText('SLIP4821');
  // No cash on the bill: no "cash received" box; Enter on the blank line goes on to Post.
  await expect(field(p, 'cashReceived')).toBeHidden();
  await d.key('Enter');
  await expect(c.postButton).toBeFocused();

  await c.askPost();
  await expect(p.locator('[data-cf-field=promptModes]')).toContainText('Card');
  await c.confirmPost();
  await d.watch.visit('posted with old gold and card');
  const packet = `${(await p.locator('[data-cf-field=invoiceNo]').innerText()).trim()}-1`;
  await expect(p.locator('[data-cf-field=oldGoldPackets]')).toContainText(packet);

  // What the server stored, not what a screen says.
  const api = await Api.owner();
  try {
    const bill = await api.get<any>(`sales/invoices/${billIdOf(p)}`);
    expect(bill.oldGold).toHaveLength(1);
    expect(bill.oldGold[0]).toMatchObject({ description: 'Old chain', metalType: 'GOLD' });
    expect([bill.oldGold[0].fineWt, bill.oldGold[0].ratePerGram, bill.oldGold[0].amount].map(Number)).toEqual([1.832, 8400, 15388.8]);
    expect(bill.payments).toHaveLength(1);
    expect(bill.payments[0]).toMatchObject({ mode: 'CARD', reference: 'SLIP4821' });
    expect(dec(String(bill.payments[0].amount))).toBe(net);
    expect(dec(String(bill.totals.netPayable))).toBe(net);
    expect(dec(String(bill.totals.oldGoldTotal))).toBe(dec('15388.80'));
  } finally {
    await api.dispose();
  }

  const ledger = new Ledger();
  ledger.sale(net, { CARD: net });
  expectStrip(before, await readStrip(office), ledger);
  await expectCashHidden(d, true);

  // The second weighing (D22). The cashier who took the packet can't weigh it, and sees why.
  await p.goto('/old-gold/weigh');
  const mine = p.locator('[data-cf-part=waiting] tbody tr', { hasText: packet });
  await expect(mine).toContainText('someone else must weigh it');
  await mine.locator('td').first().dblclick();
  await expect(p.locator('[data-cf-field="oldGold.error"]')).toContainText(packet);

  // Another cashier does, blind: no figure of the bill is on the page, nor in anything the server sent, before the save.
  const second = await desks('cashier2');
  const q = second.page;
  const answers: string[] = [];
  q.on('response', async (r) => { if (r.url().includes('/api/old-gold/')) answers.push(await r.text().catch(() => '')); });
  await q.goto('/old-gold/weigh');
  const row = q.locator('[data-cf-part=waiting] tbody tr', { hasText: packet });
  await row.locator('td').first().click();
  await second.key('Enter');
  await expect(field(q, 'grossWt')).toBeFocused();
  await second.type('2');
  await second.key('Enter');
  await second.key('Enter'); // nothing to take off
  await expect(field(q, 'touchPercent')).toBeFocused();
  await second.type('75');
  await expect(q.locator('main')).not.toContainText('15,388.80');
  expect(answers.join(' '), 'the list to weigh carries no figure').not.toMatch(/15388|1\.832|91\.6|Old chain/);
  await second.watch.visit('weighing old gold, blind');
  await second.key('F9');
  await expect(q.locator('[data-cf-part=confirmWeigh]')).toBeFocused();
  await second.key('F9');
  // 2.000 g at 75 % = 1.500 g fine = 12,600.00: 2,788.80 less than the bill.
  await expect(q.locator('[data-cf-field="oldGold.difference"]')).toContainText('-₹2,788.80');
  await expect(field(q, 'reason')).toBeFocused();
  await second.watch.visit('old gold weighed, a reason needed', { focus: field(q, 'reason') });
  await second.type('The machine says 75');
  await second.key('F9');
  await expect(q.locator('[data-cf-field="oldGold.reasonSaved"]')).toContainText('The machine says 75');

  // The manager's book: in the safe, both sets of figures, both names, the reason.
  await office.page.goto('/old-gold');
  await expect(office.page.locator('[data-cf-part=lots]')).toBeVisible();
  await expect(office.page.locator('[data-cf-part=lots] tbody tr', { hasText: packet }), 'no longer open').toHaveCount(0);
  await field(office.page, 'show').click();
  await office.page.getByRole('option', { name: 'With a large difference' }).click();
  await office.key('F9');
  const lot = office.page.locator('[data-cf-part=lots] tbody tr', { hasText: packet });
  await expect(lot).toContainText('In the safe');
  await expect(lot).toContainText('-2,788.80');
  await lot.locator('td').first().click();
  await office.key('Enter');
  await expect(office.page.locator('[data-cf-field="oldGold.checks"]')).toContainText('The machine says 75');
  await office.watch.visit('old gold book, one packet');

  // Out of the safe to a refiner (D22, step 2). What must come back is the second weighing's 1.500 g, not the bill's 1.832 g.
  const m = office.page;
  await m.goto('/old-gold/send');
  const inSafe = m.locator('[data-cf-part=safe] tbody tr', { hasText: packet });
  await inSafe.locator('td', { hasText: packet }).click();
  await office.key('Space');
  await expect(m.locator('[data-cf-field="oldGold.sums"]')).toContainText('fine 1.500 g');
  await expect(m.locator('[data-cf-field="oldGold.young"]')).toBeVisible(); // taken in today
  await office.key('F6');
  await expect(field(m, 'partyId')).toBeFocused();
  await office.type(REFINER);
  await expect(m.getByRole('option', { name: new RegExp(REFINER) })).toBeVisible();
  await office.key('Enter');
  await expect(field(m, 'partyId')).toHaveValue(new RegExp(REFINER));
  await office.watch.visit('sending old gold out');
  await office.key('F9');
  const ask = m.locator('mat-dialog-container');
  await ask.getByRole('button', { name: 'Send out' }).click();
  await expect(m).toHaveURL(/\/old-gold\/batches\/\d+$/);
  await expect(m.locator('[data-cf-field="oldGold.expected"]')).toHaveText('1.500');

  // The bar comes back: 1.480 g at 99.5 % is 1.473 g fine, so 0.027 g is lost.
  await field(m, 'barWt').click();
  await office.type('1.48');
  await office.key('Enter');
  await expect(field(m, 'touchPercent')).toBeFocused();
  await office.type('99.5');
  await expect(m.locator('[data-cf-field="oldGold.preview"]')).toContainText('loss 0.027 g');
  await office.watch.visit('what came back from the refiner');
  await office.key('F9');
  await ask.getByRole('button', { name: 'Save the result' }).click();
  await expect(m.locator('[data-cf-field="oldGold.loss"]')).toContainText('0.027 (1.80 %)');
  const barNo = /\S+-BAR/.exec(await m.locator('[data-cf-field="oldGold.barNo"]').innerText())![0];
  await office.watch.visit('a melted batch');

  // The bar is weighed blind again, by somebody else.
  await q.goto('/old-gold/weigh');
  const bar = q.locator('[data-cf-part=waiting] tbody tr', { hasText: barNo });
  await bar.locator('td').first().click();
  await second.key('Enter');
  await expect(field(q, 'grossWt')).toBeFocused();
  await second.type('1.48');
  await second.key('Enter');
  await second.key('Enter');
  await expect(field(q, 'touchPercent')).toBeFocused();
  await second.type('99.5');
  await second.key('F9');
  await expect(q.locator('[data-cf-part=confirmWeigh]')).toBeFocused();
  await second.key('F9');
  await expect(q.locator('[data-cf-field="oldGold.difference"]')).toContainText('0.00');
});
