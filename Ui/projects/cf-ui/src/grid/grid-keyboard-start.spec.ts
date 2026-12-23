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

describe('cf-grid: every built-in editor starts from ctx.start', () => {
  const editorsDef: GridDef = {
    entity: { name: 'misc', rowKey: 'id', fields: [
      { name: 'note', type: 'text', label: 'NOTE' },
      { name: 'memo', type: 'textarea', label: 'MEMO' },
      { name: 'day', type: 'date', label: 'DAY' },
      { name: 'at', type: 'datetime', label: 'AT' },
      { name: 'side', type: 'radio', label: 'SIDE', options: [{ code: 'a', label: 'ALPHA' }, { code: 'b', label: 'BETA' }] },
    ] },
    columns: ['note', 'memo', 'day', 'at', 'side'].map(field => ({ field, editable: true })),
    editable: true, paging: false, allowAdd: false,
  };

  async function open(field: string, keys: string[]) {
    TestBed.configureTestingModule({ providers: [provideCfBuiltIns()] });
    const f = TestBed.createComponent(CfGrid);
    document.body.appendChild(f.nativeElement);
    f.componentRef.setInput('mode', 'Edit');
    f.componentRef.setInput('rows', [{ id: 1, note: 'old', memo: 'old', day: '2025-01-01', at: null, side: 'a' }]);
    f.componentRef.setInput('def', editorsDef);
    f.detectChanges();
    await f.whenStable();
    f.componentInstance.focusCell(1, field);
    for (const key of keys) {
      document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true }));
    }
    f.detectChanges();
    await f.whenStable();
    return { grid: f.componentInstance, input: (f.nativeElement as HTMLElement).querySelector<HTMLInputElement>('.cell-editor [data-cf-input]') };
  }

  it('text: the burst replaces the value and Enter commits it', async () => {
    const { grid } = await open('note', ['A', 'B', 'C', 'Enter']);
    expect(grid.rows()[0]['note']).toBe('ABC');
    expect(grid.dirty()).toBe(true);
  });

  it('textarea: the burst replaces the value', async () => {
    const { grid } = await open('memo', ['x', 'y']);
    expect(grid.rows()[0]['memo']).toBe('xy');
  });

  it('date: typed dd/MM/yyyy becomes the business date as soon as it parses', async () => {
    const { grid, input } = await open('day', [...'01/02/2026']);
    expect(input?.value).toBe('01/02/2026');
    expect(grid.rows()[0]['day']).toBe('2026-02-01');
  });

  it('datetime: the typed text lands in the date input (committed on blur)', async () => {
    const { input } = await open('at', [...'01/02/2026']);
    expect(input?.value).toBe('01/02/2026');
  });

  it('radio: the first option whose label starts with the key', async () => {
    const { grid } = await open('side', ['B']);
    expect(grid.rows()[0]['side']).toBe('b');
  });
});

describe('cf-grid: a lookup cell with typed text (docs §6b "Leaving a lookup")', () => {
  async function typed(keys: string[]) {
    const s = await setup();
    s.grid.focusCell(1, 'item');
    s.burst(keys);
    await s.render();
    const editor = () => s.root.querySelector<HTMLInputElement>('.cell-editor [data-cf-input]');
    const press = async (key: string, init: KeyboardEventInit = {}) => {
      document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...init }));
      await s.render();
    };
    return { ...s, editor, press };
  }

  it('Tab with several matches keeps the cell open; a second Tab leaves, keeping the message', async () => {
    const { grid, editor, press, cell } = await typed(['i', 'n']); // "in": Ring and Chain
    await press('Tab');
    expect(editor()?.value).toBe('in');
    expect(grid.rows()[0]['item']).toBeNull();
    await press('Tab');
    expect(editor()).toBeNull();
    expect(document.activeElement).toBe(cell('qty'));
    expect(grid.rows()[0]['item']).toBeNull();
    expect(grid.valid()).toBe(false); // LOOKUP_CHOOSE stays on the cell: Save is blocked
  });

  it('Tab with an exact code picks it and moves on', async () => {
    const { grid, press, cell } = await typed(['P', '2']);
    await press('Tab');
    expect(grid.rows()[0]).toMatchObject({ item: 2, itemName: 'Chain' });
    expect(document.activeElement).toBe(cell('qty'));
  });

  it('a click on empty space settles an exact code, then ends the edit', async () => {
    const { grid, editor, render } = await typed(['P', '2']);
    editor()!.blur();
    await render();
    expect(editor()).toBeNull();
    expect(grid.rows()[0]).toMatchObject({ item: 2, itemName: 'Chain' });
  });

  it('a click on empty space with one partial match keeps the cell open with the typed text', async () => {
    const { grid, editor, render } = await typed(['R', 'i', 'n']);
    editor()!.blur();
    await render();
    expect(editor()?.value).toBe('Rin');
    expect(grid.rows()[0]['item']).toBeNull();
  });

  it('flush() (Save, Search, F9) resolves the open cell first, and refuses what it cannot resolve', async () => {
    const { grid, editor, render } = await typed(['i', 'n']);
    expect(await grid.flush()).toBe(false);
    await render();
    expect(document.activeElement).toBe(editor());
    editor()!.value = 'P1';
    editor()!.dispatchEvent(new Event('input', { bubbles: true }));
    await render();
    expect(await grid.flush()).toBe(true);
    expect(grid.rows()[0]).toMatchObject({ item: 1 });
  });
});
