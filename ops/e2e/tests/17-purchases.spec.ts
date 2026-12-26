import { expect, test } from './support/fixtures';
import { Api } from './support/api';
import { field } from './support/screen';

/**
 * A supplier's bill by keyboard, two rings tagged from it, the third one missing (D27). The cost of a ring comes from the bill, and the
 * costs add up; what never got a tag is closed with a reason; a cashier sees nothing of all this.
 */
test('a purchase bill, its pieces tagged, and one that is missing', async ({ desks }) => {
  const id = Date.now().toString(36).toUpperCase();
  const supplier = `SUP${id}`;
  const owner = await Api.owner();
  let category = '';
  try {
    category = await owner.addCategory(`Bangle ${id}`);
    await owner.post('parties/save', { add: [{ partyCode: supplier, name: `Wholesale ${id}`, isCustomer: false, isSupplier: true, isActive: true }], update: [], delete: [] });
  } finally {
    await owner.dispose();
  }

  const d = await desks('manager');
  const p = d.page;
  await d.go('New purchase bill', /\/purchases\/new$/);
  await expect(field(p, 'supplierId')).toBeFocused();
  await d.type(supplier);
  await expect(p.getByRole('option', { name: new RegExp(id) })).toBeVisible();
  await d.key('Enter');
  await expect(field(p, 'supplierId')).toHaveValue(new RegExp(id));
  await field(p, 'supplierBillNo').click();
  await d.type(`A-${id}`);
  await d.key('Enter');
  await d.type('01122026');
  await d.key('F6');

  // The lines: 3 pieces, 30.000 g gross and net, charged at 94 % = 28.200 g fine at 10,000 = 2,82,000.00.
  const lines = p.locator('[data-cf-part=lines]');
  const at = (f: string) => expect(lines.locator(`td.is-active[data-cf-field="${f}"]`)).toBeVisible();
  await at('categoryId');
  await d.type(category);
  await expect(p.locator('.cf-lookup__list [role=option]').first()).toBeVisible();
  await d.key('Enter');
  await at('purityId');
  await d.type('AU916');
  await expect(p.locator('.cf-lookup__list [role=option]').first()).toBeVisible();
  await d.key('Enter');
  for (const [f, value] of [['pieces', '3'], ['grossWt', '30'], ['stoneWt', '0'], ['chargedPercent', '94'], ['ratePerGram', '10000']] as const) {
    await at(f);
    await d.type(value);
    await d.key('Enter');
  }
  await expect(lines.locator('tbody tr').first()).toContainText('2,82,000.00');
  await d.key('F6');
  await field(p, 'totalAmount').click();
  await d.type('281000');
  await expect(p.locator('[data-cf-field="purchase.difference"]')).toContainText('1,000.00');
  await d.watch.visit('a purchase bill that does not add up yet');
  await d.key('F9'); // refused, at the box
  await expect(p).toHaveURL(/\/purchases\/new$/);
  await field(p, 'totalAmount').click();
  await d.key('Control+a');
  await d.type('282000');
  await expect(p.locator('[data-cf-field="purchase.difference"]')).toBeHidden();
  await d.key('F9');
  await expect(p).toHaveURL(/\/purchases\/\d+$/);
  const billUrl = p.url();
  await expect(p.locator('[data-cf-field="purchase.left"]')).toContainText('3 of 3');
  await d.watch.visit('a stored purchase bill');

  // Alt+T: the tag screen knows everything but the weight.
  await d.key('Alt+T');
  await expect(field(p, 'grossWt')).toBeFocused();
  await expect(p.locator('[data-cf-field=fromBill]')).toContainText('Left to tag: 3');
  await d.type('10');
  await d.watch.visit('tagging from a purchase bill');
  await d.key('Control+Shift+S'); // save and next
  await expect(p.locator('[data-cf-field=fromBill]')).toContainText('Left to tag: 2');
  await expect(field(p, 'grossWt')).toBeFocused();
  await d.type('10');
  await d.key('Control+S');
  await expect(field(p, 'costAmount')).toHaveValue('94,000.00');

  // The third one never came.
  await p.goto(billUrl);
  await expect(p.locator('[data-cf-field="purchase.left"]')).toContainText('1 of 3');
  await expect(p.locator('[data-cf-part=tags] tbody tr')).toHaveCount(2);
  await d.key('Alt+C');
  await expect(field(p, 'reason')).toBeFocused();
  await d.type('One bangle missing in the tray');
  await d.key('F9');
  await expect(p.locator('[data-cf-field="purchase.mark"]')).toContainText('One bangle missing in the tray');
  await expect(p.locator('[data-cf-action=tag]')).toBeHidden();
  await d.watch.visit('a purchase bill with a closed line');

  await p.locator('[data-cf-action=account]').click();
  await expect(p.locator('[data-cf-field="supplier.balance"]')).toContainText('2,82,000.00');
  await d.watch.visit("the supplier's account");

  // A cashier who types the address is told that there is no such page.
  const c = await desks('cashier1');
  await c.page.goto(billUrl);
  await expect(c.page.locator('[data-cf-part=notFound]')).toBeVisible();
});
