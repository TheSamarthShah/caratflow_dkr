import { randomUUID } from 'node:crypto';
import { Desk, expect, test } from './support/fixtures';
import { Api, Tag } from './support/api';
import { printByKeys } from './support/print';
import { field } from './support/screen';

// Each test needs what the one before printed: after a failure the rest is skipped.
test.describe.configure({ mode: 'serial' });

/**
 * Tag labels (D26) by keyboard at 1366x768, as the manager. The printed labels are read from the print host: window.print()
 * is replaced (see Desk.open), so no real printer is tested here.
 */
let category: string;
let pieces: Tag[];

test.beforeAll(async () => {
  const owner = await Api.owner();
  try {
    await owner.cancelOpenCount('e2e: left open by an earlier run');
    category = await owner.addCategory('Label test rings');
    pieces = [];
    for (const gross of ['2.100', '2.200', '2.300', '2.400']) pieces.push(await owner.addTag({ category, purity: 'AU916', gross, makingPerGram: '450' }));
  } finally {
    await owner.dispose();
  }
});

const at = (desk: Desk, name: string) => desk.page.locator(`[data-cf-field="${name}"]`);
const prints = async (desk: Desk) => (await desk.prints()).length;

test('set up the label: another size, a test label, save', async ({ desks }) => {
  const m = await desks('manager');
  await m.go('Tag labels', /\/stock\/label-setup$/);
  const preset = field(m.page, 'preset');
  await m.watch.visit('label setup', { focus: preset });
  await preset.press('ArrowDown'); // 81 x 12 -> 66 x 10
  await expect(field(m.page, 'widthMm')).toHaveValue(/^66/);
  expect(await printByKeys(m, 'test label 66 x 10')).toContain('66 x 10 mm');
  await expect(preset, 'the cursor is still there after printing').toBeFocused();
  await m.key('F9');
  await expect(at(m, 'labels.saved')).toBeVisible();
  await m.watch.visit('label setup saved', { focus: preset });
  // The own size can be typed. Back to the usual one for the other tests.
  await preset.press('ArrowDown');
  await expect(field(m.page, 'part2W')).toBeEditable();
  await m.watch.visit('label setup own size');
  await preset.press('ArrowUp');
  await preset.press('ArrowUp');
  await expect(field(m.page, 'widthMm')).toHaveValue(/^81/);
  await m.key('F9');
  await expect(at(m, 'labels.saved')).toBeVisible();
});

test('many labels: Enter prints nothing, Ctrl+P twice prints, then the end of a jammed roll again', async ({ desks }) => {
  const m = await desks('manager');
  const panel = m.page.locator('[data-cf-part=labels]');
  const header = m.page.locator('cf-grid thead th', { hasText: 'Tag no' }).first();
  await m.page.goto('/stock');
  await expect(m.page.locator('cf-grid tbody tr').first()).toBeVisible();

  // Filter the tag numbers: from the grid up into the header, Alt+Down, the operator, both numbers.
  const between = async (first: string, last: string) => {
    await header.focus();
    await m.key('Alt+ArrowDown');
    const box = m.page.locator('cf-grid-filter input[matInput], cf-grid-filter input.mat-mdc-input-element');
    await expect(box.first()).toBeFocused();
    if ((await box.count()) === 1) {
      await m.key('Shift+Tab'); // the operator
      await m.key('Enter');
      await m.type('Between');
      await expect(m.page.locator('mat-option.mat-mdc-option-active')).toContainText('Between'); // Material waits 200 ms for more letters
      await m.key('Enter');
      await expect(box).toHaveCount(2); // "To" is drawn a moment later than Playwright types
      await m.key('Tab');
    }
    await m.retype(first);
    await m.key('Tab');
    await m.retype(last);
    await m.watch.visit(`filter from ${first === pieces[0].tagNo ? 'the first' : 'the third'}`);
    await m.key('Enter');
    await expect(m.page.locator('cf-grid-filter')).toHaveCount(0);
  };
  await between(pieces[0].tagNo, pieces[3].tagNo);
  await expect(m.page.locator('cf-grid tbody tr')).toHaveCount(4);

  await m.key('Control+p');
  await expect(at(m, 'labels.now')).toContainText('4');
  await m.watch.visit('labels panel', { focus: panel });
  await m.key('Enter');
  await m.key('Tab');
  await m.key('Enter'); // on the button too
  await expect(panel).toBeVisible();
  expect(await prints(m)).toBe(0);

  const text = await printByKeys(m, 'four labels');
  for (const p of pieces) expect(text).toContain(p.tagNo);
  await expect(at(m, 'labelsRange')).toContainText(pieces[0].tagNo);
  await expect(at(m, 'labelsRange')).toContainText(pieces[3].tagNo);
  await m.watch.visit('labels printed');

  // The roll stopped after the second label.
  await between(pieces[2].tagNo.toLowerCase(), pieces[3].tagNo.toLowerCase());
  await expect(m.page.locator('cf-grid tbody tr')).toHaveCount(2);
  await expect(at(m, 'labelsRange')).toBeVisible();
  await m.key('Control+p');
  await expect(at(m, 'labels.now')).toContainText('0');
  await m.watch.visit('labels panel, all have one');
  await m.key('Alt+i');
  await expect(at(m, 'labels.now')).toContainText('2');
  await m.watch.visit('labels panel, with reprints');
  const again = await printByKeys(m, 'two labels again');
  expect(again).toContain(pieces[2].tagNo);
  expect(again).not.toContain(pieces[1].tagNo);
});

test('one label from the tag page, and of the piece just saved while the next is typed', async ({ desks }) => {
  const m = await desks('manager');
  await m.page.goto(`/stock/tag/${pieces[0].id}`);
  await expect(m.page.locator('[data-cf-action=printLabel]')).toContainText(pieces[0].tagNo);
  await m.watch.visit('tag with label history');
  await m.key('Control+p'); // it has one: asks
  await expect(at(m, 'labelNotice')).toContainText('has a label already');
  expect(await prints(m)).toBe(0);
  await m.watch.visit('tag, one more label?');
  expect(await printByKeys(m, 'one label')).toContain(pieces[0].tagNo);
  await expect(m.page.locator('[data-cf-part=labels] tbody tr')).toHaveCount(2);

  await m.page.goto('/stock/tag/new');
  await expect(field(m.page, 'categoryId')).toBeFocused();
  await m.type(category);
  await m.key('Enter');
  await expect(field(m.page, 'purityId')).toBeFocused();
  await m.type('AU916');
  await m.key('Enter');
  const gross = field(m.page, 'grossWt');
  await expect(gross).toBeFocused();
  await m.type('3.100');
  await m.key('Control+Shift+S');
  const button = m.page.locator('[data-cf-action=printLabel]');
  await expect(button).toBeVisible();
  const saved = /Print label (\S+)/.exec(await button.innerText())![1];
  await expect(gross).toHaveValue('');
  await expect(gross).toBeFocused(); // the next piece of the same tray
  await m.type('3.2');
  await m.watch.visit('next piece half typed', { focus: gross });
  const text = await printByKeys(m, 'label of the piece before');
  expect(text).toContain(saved);
  expect(text).toContain('3.100');
  await expect(gross).toBeFocused();
  await m.type('5'); // and the typing goes on
  await expect(gross).toHaveValue('3.25');
  await m.watch.visit('label printed while typing', { focus: gross });
});

test('a closed count lists the found pieces whose label was printed again', async ({ desks }) => {
  const api = await Api.owner();
  let id: number;
  try {
    const cat = await api.lookupOne('inventory.category', category);
    const count = await api.post<{ head: { id: number } }>('stock/counts/start', { categoryId: cat.id });
    id = count.head.id;
    for (const p of pieces) await api.post(`stock/counts/${id}/scans`, { scanKey: randomUUID(), code: p.tagNo, typed: false, waitedMs: 0 });
    await api.post(`stock/counts/${id}/close`, {});
  } finally {
    await api.dispose();
  }
  const m = await desks('manager');
  await m.page.goto(`/stock/counts/${id}`);
  await expect(m.page.locator('[data-cf-field=status]')).toBeVisible();
  await m.key('Alt+8');
  await expect(at(m, 'relabelledHint')).toBeVisible();
  // Printed twice in the tests before: the first piece, and the two after the paper jam.
  const rows = m.page.locator('cf-grid tbody tr');
  await expect(rows).toHaveCount(3);
  await expect(rows.first()).toContainText(pieces[0].tagNo); // newest first
  await m.watch.visit('count result, label printed again');
});
