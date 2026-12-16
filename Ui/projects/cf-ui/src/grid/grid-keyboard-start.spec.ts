import { TestBed } from '@angular/core/testing';
import { MATERIAL_ANIMATIONS } from '@angular/material/core';
import { CfLookupSource, GridDef, provideCfLookupSource } from '@cf/ui/core';
import { provideCfBuiltIns } from '@cf/ui/editors';
import { describe, expect, it, vi } from 'vitest';
import { CfGrid } from './cf-grid';

/** Editors opened by a key: the opening key and a fast scan burst land in the cell through ctx.start. */
const ITEMS = [{ id: 1, code: 'P1', name: 'Ring' }, { id: 2, code: 'P2', name: 'Chain' }];
const def: GridDef = {
  entity: { name: 'lines', rowKey: 'id', fields: [
    { name: 'item', type: 'lookup', label: 'ITEM', storage: 'number',
      lookup: { id: 'item', valueField: 'id', displayField: 'name', codeField: 'code', map: { itemName: 'name' } } },
    { name: 'itemName', type: 'text', label: 'NAME', access: 'read' },
    { name: 'qty', type: 'number', label: 'QTY', scale: 3 },
    { name: 'kind', type: 'select', label: 'KIND', options: [{ code: 'a', label: 'ALPHA' }, { code: 'b', label: 'BETA' }] },
  ] },
  columns: [{ field: 'item', editable: true }, { field: 'itemName' }, { field: 'qty', editable: true },
    { field: 'kind', editable: true }],
  editable: true, paging: false, allowAdd: false,
};
const rows = [{ id: 1, item: null, itemName: null, qty: 1, kind: 'a' }];

const source: CfLookupSource = {
  search: vi.fn(async (_id, q) => {
    const text = q.text.toLowerCase();
    const found = ITEMS.filter(i => q.exact ? i.code.toLowerCase() === text : i.name.toLowerCase().includes(text));
    return { rows: found, total: found.length, columns: [] };
  }),
  resolve: vi.fn(async (_id, values) => ITEMS.filter(i => values.includes(i.id))),
};

async function setup() {
  TestBed.configureTestingModule({ providers: [
    provideCfBuiltIns(), provideCfLookupSource(() => source),
    { provide: MATERIAL_ANIMATIONS, useValue: { animationsDisabled: true } },
  ] });
  const f = TestBed.createComponent(CfGrid);
  const grid = f.componentInstance;
  const root = f.nativeElement as HTMLElement;
  document.body.appendChild(root);
  f.componentRef.setInput('mode', 'Edit');
  f.componentRef.setInput('rows', rows);
  f.componentRef.setInput('def', def);
  const render = async () => { f.detectChanges(); await f.whenStable(); };
  await render();
  /** Keys dispatched back to back, with no render in between: what a barcode scanner does. */
  const burst = (keys: string[]) => {
    for (const key of keys) {
      document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }));
    }
  };
  const cell = (field: string) => root.querySelector<HTMLElement>(`[data-cf-row="1"][data-cf-field="${field}"]`)!;
  return { f, grid, root, render, burst, cell };
}

describe('cf-grid: editors opened by a key', () => {
  it('lands a whole scan burst in a lazily loaded number editor, then commits and moves on', async () => {
    const { grid, render, burst, cell } = await setup();
    grid.focusCell(1, 'qty');
    burst(['5', '1', '2', 'Enter']);
    await render();
    expect(grid.rows()[0]['qty']).toBe(512);
    expect(document.activeElement).toBe(cell('kind'));
    expect(grid.dirty()).toBe(true);
  });

  it('keeps typing after the burst: the caret sits after the started text', async () => {
    const { grid, render, burst, root } = await setup();
    grid.focusCell(1, 'qty');
    burst(['4']);
    await render();
    const input = root.querySelector<HTMLInputElement>('.cell-editor input')!;
    expect(input.value).toBe('4');
    expect(input.selectionStart).toBe(1);
    expect(input.selectionEnd).toBe(1);
  });

  it('resolves a scanned code in a lookup cell before moving on (flush, no replayed Enter)', async () => {
    const { grid, render, burst, cell } = await setup();
    grid.focusCell(1, 'item');
    burst(['P', '2', 'Enter']);
    await render();
    expect(grid.rows()[0]).toMatchObject({ item: 2, itemName: 'Chain' });
    expect(document.activeElement).toBe(cell('qty'));
  });

  it('blocks submit while a lookup cell holds unresolved text', async () => {
    const { grid, render, burst } = await setup();
    grid.focusCell(1, 'item');
    burst(['P']);
    await render();
    expect(grid.submit()).toBe(false);
  });

  it('opens the lookup dialog when the lookup shortcut started the edit', async () => {
    const { grid, render, burst } = await setup();
    grid.focusCell(1, 'item');
    burst(['F2']);
    await render();
    expect(document.querySelector('cf-lookup-dialog')).toBeTruthy();
  });

  it('picks the first option whose label starts with the typed key in a select cell', async () => {
    const { grid, render, burst } = await setup();
    grid.focusCell(1, 'kind');
    burst(['b']);
    await render();
    expect(grid.rows()[0]['kind']).toBe('b');
  });
});
