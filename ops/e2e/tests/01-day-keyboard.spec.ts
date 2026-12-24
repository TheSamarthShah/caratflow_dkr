import { Counter, expect, expectStrip, Ledger, readStrip, test } from './support/fixtures';
import { expectedBill, inr } from './support/money';
import { field } from './support/screen';
import { printByKeys } from './support/print';

/**
 * Task item 2: the main day, keyboard only. The owner opens the shop: shop details, today's rates, three new pieces,
 * a bill (scan, customer, payment), post, the bills list, the print page, a void with a refund, the bill as VOID, and
 * the same piece sold again. Every screen is reached through the menu (Alt+M + its name), never with the mouse.
 */

const RATE = '7250';       // 22K sell rate per gram typed in this test (whole rupees: the expected price is exact)
const BUY = '7050';
const run = Date.now().toString(36).toUpperCase().slice(-4);
/** Three made-up pieces: gross weight (no stones, so net = gross) and a made-up HUID each. */
const PIECES = ['4.250', '6.105', '8.333'].map((gross, i) => ({ gross, makingPerGram: '450', huid: `K${run}${i + 1}` }));

test('the main day, keyboard only', async ({ desks }) => {
  const desk = await desks('owner');
  const p = desk.page;
  await desk.watch.visit('home');
  const before = await readStrip(desk, true);
  await desk.watch.visit('bills list before the day', { focus: field(p, 'number') });

  // ---- shop details (Masters > Branches): open MAIN from the list, then Enter through the form
  await desk.go('Branches', /\/s\/branch$/);
  await expect(p.getByRole('gridcell', { name: 'Main Showroom' })).toBeVisible();
  await desk.watch.visit('branches', { focus: field(p, 'code') });
  await desk.key('Alt+1');
  await desk.key('Enter');                        // opens the row (cursor stays in the list)
  await expect(field(p, 'name')).toHaveValue('Main Showroom');
  await desk.key('Enter');                        // into the form: the first editable field
  await expect(field(p, 'name')).toBeFocused();
  await desk.key('Enter');
  await expect(field(p, 'legalName')).toBeFocused();
  await desk.retype('E2E Test Jewellers Pvt Ltd');
  await desk.key('Enter');
  await desk.retype('9876500001');
  await desk.key('Enter');                        // phone → active
  await desk.key('Enter');                        // active → address (a textarea: Enter is a new line there)
  await expect(field(p, 'address')).toBeFocused();
  await desk.retype('12 Made-up Bazaar Road');
  await desk.key('Tab');
  await expect(field(p, 'city')).toBeFocused();
  await desk.retype('Testnagar');
  await desk.key('Enter');
  await desk.retype('380001');
  await desk.key('Enter');                        // the state is fixed once chosen: skipped
  await expect(field(p, 'gstin')).toBeFocused();
  await desk.retype('24ABCDE1234F1Z5');
  await desk.key('Enter');
  await expect(field(p, 'invoicePrefix')).toHaveValue('MAIN');
  await desk.key('Enter');
  await desk.retype('BIS-E2E-0001');
  await desk.watch.visit('shop details typed', { focus: field(p, 'bisLicenseNo') });
  await desk.key('Control+s');
  await expect(p.getByRole('row', { name: /MAIN Main Showroom Testnagar .*24ABCDE1234F1Z5/ })).toBeVisible();
  await expect(field(p, 'legalName')).toHaveValue('E2E Test Jewellers Pvt Ltd');
  await desk.watch.visit('shop details saved', { focus: field(p, 'name') });

  // ---- today's rate for 22K (Masters > Daily rates): blank "effective from" = now
  await desk.go('Daily rates', /\/s\/rate$/);
  await desk.watch.visit('daily rates', { focus: field(p, 'purityId') });
  await desk.type('AU916');
  await desk.key('Enter');
  await expect(field(p, 'effectiveFrom')).toBeFocused();
  await desk.key('Enter');                        // date part → time part
  await desk.key('Enter');
  await expect(field(p, 'sellRatePerGram')).toBeFocused();
  await desk.type(RATE);
  await desk.key('Enter');
  await desk.type(BUY);
  await desk.key('Enter');
  await desk.key('Control+s');
  await expect(p.getByRole('row', { name: new RegExp(`AU916 ${inr(BigInt(RATE) * 1_000_000n, 4)}`) }).first()).toBeVisible();
  // The rate chip in the top bar now says today's 22K rate, per 10 g as jewellers quote it.
  await expect(p.getByRole('navigation', { name: "Today's rates" })).toContainText(`22K₹${inr(BigInt(RATE) * 10_000_000n, 0)}/10 g`);
  await desk.watch.visit('rate saved');

  // ---- three pieces (Stock > New tag), Ctrl+Shift+S = save and the next piece of the same tray
  await desk.go('New tag', /\/stock\/tag\/new$/);
  await desk.watch.visit('new tag', { focus: field(p, 'categoryId') });
  const tagNos: string[] = [];
  for (const [i, piece] of PIECES.entries()) {
    if (i === 0) {
      await desk.type('RING');
      await desk.key('Enter');
      await expect(field(p, 'purityId')).toBeFocused();
      await desk.type('AU916');
      await desk.key('Enter');
    }
    await expect(field(p, 'grossWt')).toBeFocused();
    await desk.type(piece.gross);
    await desk.key('Enter');                      // making type (from the category) → making value (450 from RING)
    await desk.key('Enter');
    await expect(field(p, 'makingValue')).toHaveValue(/^450/);
    await desk.key('Enter');                      // → supplier
    await desk.key('Enter');                      // → cost
    await desk.type('15000');
    await desk.key('Enter');                      // → received on (today by default)
    await desk.key('F6');                         // stones grid
    await desk.key('F6');                         // HUID grid
    await expect(p.locator('td.cdk-column-huid').first()).toBeFocused();
    await desk.type(piece.huid);
    await desk.key('Enter');
    const last = i === PIECES.length - 1;
    await desk.watch.visit(`piece ${i + 1} typed`);
    await desk.key(last ? 'Control+s' : 'Control+Shift+s');
    const saved = p.locator('[data-cf-field=lastSaved]').or(p.locator('.cf-screenbar__doc[data-cf-field=tagNo]'));
    // Wait for a NEW tag number: the label still shows the previous piece until this save is answered.
    await expect.poll(async () => {
      const m = /RG\d{5}/.exec(await saved.first().innerText());
      return m && !tagNos.includes(m[0]) ? m[0] : null;
    }, { message: `piece ${i + 1} gets its own tag number` }).not.toBeNull();
    tagNos.push(/RG\d{5}/.exec(await saved.first().innerText())![0]);
    await expect(p.locator('[data-cf-field=warning]'), 'a piece with a HUID saves without a warning').toHaveCount(0);
    // The saved tag's Status field shows IN_STOCK: a known bug with a test of its own (10-known-bugs).
    await desk.watch.visit(`piece ${i + 1} saved`, { focus: last ? null : field(p, 'grossWt'), allowKeys: /^IN_STOCK$/ });
  }

  // ---- the bill: scan the three pieces, a walk-in customer, cash by F8, post with F9 twice
  const counter = new Counter(desk);
  await desk.go('Bill', /\/sales\/bill\/new$/);
  await desk.watch.visit('blank bill', { focus: counter.scanBox });
  for (const no of tagNos) await counter.scan(no);
  await desk.watch.visit('three pieces scanned', { focus: counter.scanBox });
  const expected = expectedBill(PIECES, RATE);
  const net = await counter.netPayable();
  expect(inr(net), 'net payable = the test\'s own sum of rounded lines').toBe(inr(expected.net));
  await expect(p.locator('[data-cf-part=totals]')).toContainText(inr(expected.taxable));
  await expect(p.locator('[data-cf-part=totals]')).toContainText(inr(expected.invoice));

  await counter.walkIn('Meera Testbuyer', '9876500222', '7 Imaginary Street, Testnagar');
  await desk.key('Enter');                        // state left blank (the branch's) → the lines
  await desk.watch.visit('customer typed');
  const received = net + 1_000_000_000n - (net % 1_000_000_000n); // the next ₹1,000 note
  await counter.payCashByF8(inr(received).replace(/,/g, ''));
  await expect(p.locator('[data-cf-field=change]')).toContainText(inr(received - net));
  await desk.watch.visit('paid in cash', { focus: counter.postButton });
  await counter.askPost();
  await expect(counter.prompt).toContainText(`₹${inr(net)}`);
  await expect(counter.prompt).toContainText('Meera Testbuyer');
  await desk.watch.visit('confirm post', { focus: counter.prompt });
  const invoiceNo = await counter.confirmPost();
  await expect(p.locator('[data-cf-field=changeGiven]')).toContainText(inr(received - net));
  await expect(p).toHaveURL(/\/sales\/bill\/\d+$/);
  await desk.watch.visit('posted', { focus: counter.posted });

  // ---- the bills list: Alt+P from the counter
  await desk.key('Alt+P');
  await expect(p).toHaveURL(/\/sales\/bills$/);
  const row = p.getByRole('row', { name: new RegExp(invoiceNo.replace(/\//g, '\\/')) });
  await expect(row).toContainText('Meera Testbuyer');
  await expect(row).toContainText(inr(net));
  await expect(row).toContainText('Posted');
  await desk.watch.visit('bills list after the post', { focus: field(p, 'number') });

  // Open it from the list by keyboard: Tab to the grid (one tab stop), Enter on the row.
  for (let i = 0; i < 15 && !(await desk.focused()).startsWith('invoiceNo'); i++) await desk.key('Tab');
  expect(await desk.focused()).toBe('invoiceNo');
  await desk.key('Enter');
  await expect(p.locator('[data-cf-field=invoiceNo]')).toHaveText(invoiceNo);

  // ---- the print page (Ctrl+P)
  const printed = await printByKeys(desk, 'print page (original)');
  expect(printed).toContain(invoiceNo);
  expect(printed).toContain('Original for recipient');
  expect(printed).toContain('E2E Test Jewellers Pvt Ltd');
  expect(printed).toContain('24ABCDE1234F1Z5');
  expect(printed).toContain(inr(net));
  for (const no of tagNos) expect(printed).toContain(no);

  // ---- void with a refund (F4, reason, F4)
  await counter.voidByKeys('Customer returned the pieces (made-up test reason)');
  await expect(p.locator('[data-cf-field=voidRefunds]')).toContainText(`Cash ₹${inr(net)}`);
  await desk.watch.visit('voided', { focus: counter.posted });
  const voidPrint = await printByKeys(desk, 'print page (VOID copy)');
  expect(voidPrint).toContain('VOID');

  // ---- VOID in the list
  await desk.key('Alt+P');
  const voidRow = p.getByRole('row', { name: new RegExp(invoiceNo.replace(/\//g, '\\/')) });
  await expect(voidRow).toContainText('Void');
  // Back to the list keeps it as it was, with the cursor on the bill that was opened from it (D18 "Back keeps the list").
  await desk.watch.visit('bills list after the void', { focus: voidRow.locator('td.cdk-column-invoiceNo') });

  // ---- the same piece again, on a new bill
  await desk.go('Bill', /\/sales\/bill\/new$/);
  await counter.scan(tagNos[0]);
  const net2 = await counter.netPayable();
  expect(inr(net2)).toBe(inr(expectedBill([PIECES[0]], RATE).net));
  await desk.key('F8');
  await expect(field(p, 'cashReceived')).toBeFocused();
  await desk.key('Enter');                        // nothing typed in "cash received": on to Post
  await expect(counter.postButton).toBeFocused();
  await counter.askPost();
  const invoiceNo2 = await counter.confirmPost();
  expect(invoiceNo2).not.toBe(invoiceNo);
  await desk.watch.visit('the piece sold again', { focus: counter.posted });

  // ---- money: the strip moved by exactly what this test did
  const l = new Ledger();
  l.sale(net, { CASH: net });
  l.void(net, { CASH: net });
  l.sale(net2, { CASH: net2 });
  expectStrip(before, await readStrip(desk, true), l);
  await desk.watch.visit('bills list at the end of the day', { focus: field(p, 'number') });
});
