import { Counter, expect, expectCashHidden, expectStrip, Ledger, readStrip, test } from './support/fixtures';
import { printByKeys } from './support/print';
import { prepare } from './support/setup';

/**
 * An estimate by keyboard (D19): two pieces priced at the counter and saved as an estimate (Alt+Q), printed, then
 * turned into a bill (Alt+I) of which the customer takes one piece. The estimate is then "Part sold" and names the bill.
 */
test('an estimate: saved, printed, turned into a bill of one of its two pieces, part sold', async ({ desks }) => {
  const [ring, chain] = await prepare('7900', ['3.000', '4.000']);
  const d = await desks('cashier1');
  const p = d.page;
  // The drawer strip is read by the manager in a window of their own: the cashier may not see the day's cash (D21).
  const office = await desks('manager');
  const before = await readStrip(office);
  const c = new Counter(d);

  await c.openNew();
  await c.scan(ring.tagNo);
  await c.scan(chain.tagNo);
  const offered = await c.net.innerText();
  await d.key('Alt+q');
  await expect(p).toHaveURL(/\/sales\/estimate\/\d+$/);
  const estimateUrl = new URL(p.url()).pathname;
  const status = p.locator('[data-cf-field=status]');
  await expect(status).toHaveText('Open');
  const no = (await p.locator('[data-cf-field=estimateNo]').innerText()).trim();
  expect(no).toMatch(/^MAIN\/E\d{4}\/\d{6}$/);
  await expect(p.locator('[data-cf-field=netPayable]')).toHaveText(offered);
  await expect(p.locator('[data-cf-part=lines]')).toContainText(ring.tagNo);
  await expect(p.locator('[data-cf-part=lines]')).toContainText(chain.tagNo);
  await d.watch.visit('estimate saved');

  const paper = await printByKeys(d, 'estimate print');
  expect(paper).toContain(no);
  expect(paper).toContain(ring.tagNo);
  expect(paper).toContain(chain.tagNo);

  // Alt+I: a new bill from the estimate, both pieces on it; the customer takes only the ring.
  await d.key('Alt+i');
  await expect(p).toHaveURL(/\/sales\/bill\/new\?estimate=\d+$/);
  await expect(p.locator('[data-cf-field=fromEstimate]')).toBeVisible();
  await expect(c.lineRow(ring.tagNo)).toBeVisible();
  await expect(c.lineRow(chain.tagNo)).toBeVisible();
  await c.priced();
  await d.key('Alt+3');
  await expect(p.locator('[data-cf-part=lines] td.is-active')).toBeVisible();
  await d.key('ArrowDown');
  await expect(p.locator('[data-cf-part=lines] tr', { has: p.locator('td.is-active') })).toContainText(chain.tagNo);
  await d.key('Control+Delete');
  await expect(c.lineRow(chain.tagNo)).toHaveCount(0);
  const net = await c.netPayable();
  await d.key('F8');
  await d.key('Enter');
  await expect(c.postButton).toBeFocused();
  await c.askPost();
  const invoiceNo = await c.confirmPost();
  await expect(p.locator('[data-cf-field=estimateNo]')).toContainText(no);
  await d.watch.visit('bill from the estimate');

  // The estimate now says what happened to it.
  await p.goto(estimateUrl);
  await expect(status).toHaveText('Part sold');
  await expect(p.locator('[data-cf-field=bills]')).toContainText(invoiceNo);
  await d.watch.visit('estimate part sold');

  // And so does the estimates list (Alt+O).
  await d.key('Alt+o');
  await expect(p).toHaveURL(/\/sales\/estimates$/);
  await expect(p.getByRole('row', { name: new RegExp(no.replace(/\//g, '\\/')) })).toContainText('Part sold');

  const ledger = new Ledger();
  ledger.sale(net, { CASH: net });
  expectStrip(before, await readStrip(office), ledger);
  await expectCashHidden(d, true);
});
