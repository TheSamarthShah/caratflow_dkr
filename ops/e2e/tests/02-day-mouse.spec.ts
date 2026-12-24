import { Api, Tag } from './support/api';
import { Counter, expect, expectCashHidden, expectStrip, Ledger, readStrip, test } from './support/fixtures';
import { dec, expectedBill, inr, parseInr } from './support/money';
import { field } from './support/screen';

/**
 * Task item 3: the same bill with the mouse only. Text is typed into boxes, but Enter is never pressed: every step is a
 * click (Add, Fill due, Post, the confirm panel's Post, Print, Void, Void now). A listener counts every Enter that
 * reaches the page; the test fails if there is one.
 */

const RATE = '7300';
let pieces: Tag[] = [];

test.beforeAll(async () => {
  const owner = await Api.owner();
  await owner.ensureShopDetails();
  await owner.addRate('AU916', RATE, '7100');
  pieces = [];
  for (const gross of ['3.210', '5.555', '7.007']) pieces.push(await owner.addTag({ category: 'RING', purity: 'AU916', gross, makingPerGram: '450' }));
  await owner.dispose();
});

test('the same bill with the mouse only, never pressing Enter', async ({ desks }) => {
  const desk = await desks('cashier1', false);
  const p = desk.page;
  await p.addInitScript(() => {
    // Kept in sessionStorage: page loads (a typed address) would reset a plain variable.
    document.addEventListener('keydown', (e) => {
      if (e.key === 'Enter') sessionStorage.setItem('e2eEnters', String(Number(sessionStorage.getItem('e2eEnters') ?? 0) + 1));
    }, true);
  });

  // ---- sign in with clicks
  await p.goto('/');
  await p.locator('[data-cf-field=loginName]').click();
  await p.locator('[data-cf-field=loginName]').fill(desk.login);
  await p.locator('[data-cf-field=password]').click();
  await p.locator('[data-cf-field=password]').fill(desk.password);
  await p.locator('[data-cf-action=signIn]').click();
  await expect(p.getByRole('heading', { name: /Welcome/ })).toBeVisible();
  await desk.watch.visit('home (mouse)');
  // The drawer strip is read by the manager in a window of their own: the cashier may not see the day's cash (D21).
  const office = await desks('manager');
  const before = await readStrip(office);

  // ---- to the counter through the home card
  await p.goto('/');
  await p.locator('a.home__card[data-cf-action="open:/sales/bill/new"]').click();
  const counter = new Counter(desk);
  await expect(counter.scanBox).toBeFocused();
  await desk.watch.visit('blank bill (mouse)', { focus: counter.scanBox });

  // ---- each tag typed, then the Add button
  for (const t of pieces) {
    await counter.scanBox.click();
    await counter.scanBox.pressSequentially(t.tagNo);
    await p.locator('[data-cf-action=addTag]').click();
    await expect(counter.lineRow(t.tagNo)).toBeVisible();
    await expect(counter.scanBox, 'after Add the cursor is back in the scan box').toBeFocused();
  }
  const expected = expectedBill(pieces, RATE);
  const net = await counter.netPayable();
  expect(inr(net)).toBe(inr(expected.net));

  // ---- customer by clicks
  await field(p, 'custName').click();
  await field(p, 'custName').pressSequentially('Ravi Mousebuyer');
  await field(p, 'custPhone').click();
  await field(p, 'custPhone').pressSequentially('9876500333');
  await field(p, 'custAddress').click();
  await field(p, 'custAddress').pressSequentially('3 Pretend Road, Testnagar');
  await desk.watch.visit('customer (mouse)');

  // ---- Fill due (the F8 button), cash received, Post
  await counter.priced();
  await p.locator('[data-cf-action=fillDue]').click();
  await expect(p.locator('[data-cf-field=paid]')).toHaveText(inr(net));
  await field(p, 'cashReceived').click();
  const received = net + dec('500');
  await field(p, 'cashReceived').pressSequentially(inr(received).replace(/,/g, ''));
  await expect(p.locator('[data-cf-field=change]')).toContainText(inr(dec('500')));
  await counter.priced();
  await expect(counter.postButton).toBeEnabled();
  await desk.watch.visit('paid (mouse)');
  await counter.postButton.click();
  await expect(counter.prompt).toBeVisible();
  await desk.watch.visit('confirm post (mouse)');
  await p.locator('[data-cf-action=confirmPost]').click();
  const invoiceNo = await counter.waitPosted();
  await expect(p.locator('[data-cf-field=changeGiven]')).toContainText(inr(dec('500')));
  await desk.watch.visit('posted (mouse)');

  // ---- print with the Print button
  const printsBefore = (await desk.prints()).length;
  await p.locator('[data-cf-action=print]').click();
  await expect.poll(async () => (await desk.prints()).length).toBe(printsBefore + 1);
  expect((await desk.prints())[printsBefore].text).toContain(invoiceNo);
  await p.evaluate(() => window.dispatchEvent(new Event('afterprint')));
  await expect(p.locator('.cf-print-host')).toHaveCount(0);

  // ---- the bills list through the menu button, the bill by double click
  await p.getByRole('button', { name: /Menu/ }).click();
  await p.locator('[data-cf-field=menuSearch]').pressSequentially('Posted bills');
  await p.getByRole('option', { name: /Posted bills/ }).first().click();
  await expect(p).toHaveURL(/\/sales\/bills$/);
  const row = p.getByRole('row', { name: new RegExp(invoiceNo.replace(/\//g, '\\/')) });
  await expect(row).toContainText('Ravi Mousebuyer');
  await desk.watch.visit('bills list (mouse)');
  await row.dblclick();
  await expect(p.locator('[data-cf-field=invoiceNo]')).toHaveText(invoiceNo);

  // ---- void with the Void button, the reason, Void now
  await p.locator('[data-cf-action=void]').click();
  const panel = p.locator('[data-cf-part=void]');
  await expect(panel).toBeVisible();
  await field(panel, 'reason').click();
  await field(panel, 'reason').pressSequentially('Wrong size, refunded (made-up)');
  await desk.watch.visit('void panel (mouse)');
  await panel.locator('[data-cf-action=confirmVoid]').click();
  await counter.waitVoided();
  await expect(p.locator('[data-cf-field=voidRefunds]')).toContainText(`Cash ₹${inr(net)}`);
  await desk.watch.visit('voided (mouse)');

  // ---- the first piece again: Next bill button, Add, Fill due, Post, Post
  await p.locator('[data-cf-action=nextBill]').click();
  await expect(counter.scanBox).toBeFocused();
  await counter.scanBox.pressSequentially(pieces[0].tagNo);
  await p.locator('[data-cf-action=addTag]').click();
  await expect(counter.lineRow(pieces[0].tagNo)).toBeVisible();
  const net2 = await counter.netPayable();
  expect(inr(net2)).toBe(inr(expectedBill([pieces[0]], RATE).net));
  await p.locator('[data-cf-action=fillDue]').click();
  await expect(p.locator('[data-cf-field=paid]')).toHaveText(inr(net2));
  await counter.priced();
  await counter.postButton.click();
  await p.locator('[data-cf-action=confirmPost]').click();
  await counter.waitPosted();
  await desk.watch.visit('sold again (mouse)');

  const l = new Ledger();
  l.sale(net, { CASH: net });
  l.void(net, { CASH: net });
  l.sale(net2, { CASH: net2 });
  expectStrip(before, await readStrip(office), l);
  await expectCashHidden(desk); // by its address: no keys
  expect(parseInr(inr(net))).toBe(net);
  expect(await p.evaluate(() => Number(sessionStorage.getItem('e2eEnters') ?? 0)), 'Enter presses that reached the page').toBe(0);
});
