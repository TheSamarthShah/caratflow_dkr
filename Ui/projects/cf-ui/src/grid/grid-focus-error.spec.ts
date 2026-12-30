import { TestBed } from '@angular/core/testing';
import { GridDef } from '@cf/ui/core';
import { provideCfBuiltIns } from '@cf/ui/editors';
import { describe, expect, it } from 'vitest';
import { CfGrid } from './cf-grid';

/**
 * focusFirstError(): after a failed submit the cursor goes to the cell that shows the error, not to the first editable
 * cell (which may be fine). Rows are added as NEW rows: cf-grid validates only new and changed rows.
 */
const def: GridDef = {
  entity: { name: 'refunds', rowKey: 'id', fields: [
    { name: 'mode', type: 'text', label: 'MODE', required: true },
    { name: 'amount', type: 'number', label: 'AMOUNT', scale: 2, required: true },
    { name: 'reference', type: 'text', label: 'REFERENCE', required: true },
  ] },
  columns: [{ field: 'mode', editable: true }, { field: 'amount', editable: true }, { field: 'reference', editable: true }],
  editable: true, paging: false,
};

async function setup() {
  TestBed.configureTestingModule({ providers: [provideCfBuiltIns()] });
  const f = TestBed.createComponent(CfGrid);
  const grid = f.componentInstance;
  const root = f.nativeElement as HTMLElement;
  document.body.appendChild(root);
  f.componentRef.setInput('mode', 'Edit');
  f.componentRef.setInput('rows', []);
  f.componentRef.setInput('def', def);
  const render = async () => { f.detectChanges(); await f.whenStable(); };
  await render();
  return { grid, root, render };
}

describe('cf-grid: focusFirstError', () => {
  it('puts the cursor in the first cell with an error, in Enter order', async () => {
    const { grid, render } = await setup();
    grid.addRow({ mode: 'CASH', amount: 100, reference: 'R1' }, 'system');
    const second = grid.addRow({ mode: 'UPI', amount: 50, reference: null }, 'system')!;
    grid.addRow({ mode: null, amount: 10, reference: null }, 'system');
    await render();

    expect(grid.submit()).toBe(false);
    await render();
    expect(grid.focusFirstError()).toBe(true);

    const active = document.activeElement as HTMLElement;
    expect(active.getAttribute('data-cf-field')).toBe('reference');
    expect(active.getAttribute('aria-invalid')).toBe('true');
    expect(grid.errors()[0]).toMatchObject({ rowKey: second, field: 'reference' });
  });

  it('returns false and leaves the focus alone when no cell shows an error', async () => {
    const { grid, render } = await setup();
    grid.addRow({ mode: 'CASH', amount: 100, reference: 'R1' }, 'system');
    await render();
    const before = document.activeElement;
    expect(grid.submit()).toBe(true);
    expect(grid.focusFirstError()).toBe(false);
    expect(document.activeElement).toBe(before);
  });
});

describe('cf-grid: Enter and then a shortcut, faster than the grid draws', () => {
  it('leaves the cursor where the shortcut put it; without one it goes to the next cell', async () => {
    const { grid, root, render } = await setup();
    const key = grid.addRow({ mode: 'CASH', amount: 100, reference: 'R1' }, 'system')!;
    await render();
    const box = document.body.appendChild(document.createElement('input'));
    const enter = async () => {
      grid.focusCell(key, 'mode');
      await render();
      const press = () => document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key: 'Enter', bubbles: true, cancelable: true }));
      press(); // opens the cell
      await render();
      press(); // commits; the next cell gets the cursor once the grid is drawn
    };

    await enter();
    await render();
    expect(document.activeElement?.closest('td')?.getAttribute('data-cf-field')).toBe('amount');

    await enter();
    box.focus(); // F8 on a screen: the scan box
    await render();
    expect(document.activeElement).toBe(box);
    box.remove();
    root.remove();
  });

  it('a save in the same moment as the last digit waits for the cell and takes the digit along', async () => {
    const { grid, root, render } = await setup();
    const key = grid.addRow({ mode: 'CASH', amount: 100, reference: 'R1' }, 'system')!;
    await render();
    grid.focusCell(key, 'amount');
    await render();
    document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key: '5', bubbles: true, cancelable: true }));
    const flushed = grid.flush();
    await render();
    expect(await flushed).toBe(true);
    expect(grid.submit()).toBe(true);
    expect(grid.rows()[0]['amount']).toBe(5);
    root.remove();
  });

  it.each([true, false])('keeps what was typed when the shortcut comes before the cell can take the cursor (Enter first: %s)', async (enter) => {
    const { grid, root, render } = await setup();
    const key = grid.addRow({ mode: 'CASH', amount: 100, reference: 'R1' }, 'system')!;
    await render();
    const box = document.body.appendChild(document.createElement('input'));
    grid.focusCell(key, 'amount');
    await render();
    const press = (k: string) => document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key: k, bubbles: true, cancelable: true }));
    press('2'); // opens the editor, which is drawn later: the keys are kept until then
    press('0');
    if (enter) press('Enter');
    box.focus();
    await render();
    await render();
    expect(document.activeElement).toBe(box);
    expect(grid.rows()[0]['amount']).toBe(20);
    expect(root.querySelector('.cell-editor')).toBeNull();
    box.remove();
    root.remove();
  });
});
