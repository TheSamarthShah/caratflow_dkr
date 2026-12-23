import { TestBed } from '@angular/core/testing';
import { cellKey, CfScreenParts, GridDef, Mode } from '@cf/ui/core';
import { provideCfBuiltIns } from '@cf/ui/editors';
import { describe, expect, it, vi } from 'vitest';
import { CfGrid } from './cf-grid';

const def: GridDef = {
  entity: { name: 'lines', rowKey: 'id', fields: [
    { name: 'code', type: 'text', key: 'primary', label: 'CODE', required: true },
    { name: 'qty', type: 'number', label: 'QTY', scale: 2, required: true },
    { name: 'total', type: 'number', label: 'TOTAL', scale: 2, formula: 'qty * ctx_rate', access: 'read' },
    { name: 'note', type: 'text', label: 'NOTE' },
  ] },
  columns: [{ field: 'code', editable: true }, { field: 'qty', editable: true },
    { field: 'total' }, { field: 'note', editable: true }],
  editable: true, paging: false,
};
const rows = [{ id: 7, code: 'B', qty: 1, total: 5, note: 'one' }, { id: 2, code: 'A', qty: 2, total: 10, note: 'two' }];

async function setup(mode: Mode = 'Edit') {
  TestBed.configureTestingModule({ providers: [provideCfBuiltIns()] });
  const f = TestBed.createComponent(CfGrid);
  const grid = f.componentInstance;
  const root = f.nativeElement as HTMLElement;
  const input = () => root.querySelector<HTMLInputElement>('.cell-editor input')!;
  const body = () => root.querySelectorAll('tbody tr');
  f.componentRef.setInput('mode', mode);
  f.componentRef.setInput('rows', rows);
  f.componentRef.setInput('context', { rate: 5 });
  f.componentRef.setInput('def', def);
  const render = async () => { f.detectChanges(); await f.whenStable(); };
  await render();
  const press = async (key: string, options: KeyboardEventInit = {}) => {
    document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, cancelable: true, ...options }));
    await render();
  };
  const write = async (value: string) => {
    input().value = value;
    input().dispatchEvent(new Event('input'));
    await render();
  };
  grid.focusFirst();
  return { f, grid, root, input, press, write, body, render };
}

describe('editable CfGrid', () => {
  it('marks cells like the design DataGrid: is-active, is-editing with a bare cell input, calculated columns', async () => {
    const { press, root, input, render } = await setup();
    await render();
    const cell = (row: number, field: string) => root.querySelector<HTMLElement>(`[data-cf-row="${row}"][data-cf-field="${field}"]`)!;
    // focusFirst() put focus on the first editable cell: the active ring, no editor yet.
    expect(cell(7, 'qty').classList).toContain('is-active');
    expect(root.querySelectorAll('td.is-active')).toHaveLength(1);
    // Cells you can't type into sit on the sunken ground; editable ones don't.
    expect(cell(7, 'total').classList).toContain('cf-col--calc');
    expect(cell(7, 'qty').classList).not.toContain('cf-col--calc');
    expect(cell(7, 'qty').classList).toContain('cf-num');

    await press('Enter');
    expect(cell(7, 'qty').classList).toContain('is-editing');
    expect(cell(7, 'qty').classList).not.toContain('is-active'); // the editing ring replaces it
    expect(input().classList).toContain('cf-cell-input'); // bare input, never a mat-form-field
    expect(cell(7, 'qty').querySelector('mat-form-field, .cf-input')).toBeNull();

    await press('Escape');
    expect(cell(7, 'qty').classList).not.toContain('is-editing');
  });

  it('edits live, cancels the typed replacement and restores the source', async () => {
    const { grid, input, press, write, root } = await setup();
    grid.setCell(7, 'qty', 3, 'scale');
    await press('4');
    expect(input().value).toBe('4');
    expect(grid.rows()[0]['total']).toBe(20);
    await write('6.125');
    expect(grid.valid()).toBe(false);
    expect(root.querySelector('.is-error')).toBeTruthy();
    await press('Escape');
    expect(input()).toBeNull();
    expect(grid.rows()[0]).toMatchObject({ qty: 3, total: 15 });
    expect(root.querySelector('.is-machine.is-dirty')).toBeTruthy();
    expect(grid.valid()).toBe(true);
    expect(grid.setCell(7, 'code', 'x').ok).toBe(false);
  });

  it('commits and wraps past calculated cells and existing primary keys, Tab goes back', async () => {
    const { press, write, grid, root } = await setup();
    await press('Enter');
    expect(root.querySelectorAll('.cell-editor')).toHaveLength(1);
    await write('8');
    await press('Enter');
    expect(document.activeElement?.getAttribute('data-cf-field')).toBe('note');
    await press('F2');
    await press('Enter');
    expect(document.activeElement).toBe(root.querySelector('[data-cf-row="2"][data-cf-field="qty"]'));
    await press('Enter');
    await press('Tab', { shiftKey: true });
    expect(document.activeElement?.getAttribute('data-cf-field')).toBe('note');
    expect(grid.saveObj().update).toEqual([{ ...rows[0], qty: 8, total: 40 }]);
  });

  it('keeps exactly one blank, exits on Enter, and promotes only a committed value', async () => {
    const { grid, press, body } = await setup();
    const exit = vi.fn();
    grid.exitEnd.subscribe(exit);
    expect(body()).toHaveLength(3);
    grid.focusLast();
    await press('Home');
    await press('Enter');
    expect(exit).toHaveBeenCalledOnce();
    await press('Z');
    await press('Escape');
    expect(grid.dirty()).toBe(false);
    expect(grid.saveObj().add).toEqual([]);
    await press('Y');
    await press('Enter');
    expect(body()).toHaveLength(4);
    expect(grid.saveObj().add).toHaveLength(1);
    expect(grid.rows()).toHaveLength(3);
    expect(document.activeElement?.getAttribute('data-cf-field')).toBe('qty');
    await press('3');
    await press('Enter');
    expect(grid.saveObj().add[0]).toMatchObject({ code: 'Y', qty: 3, total: 15 });
    expect(grid.saveObj().update).toEqual([]);
  });

  describe('a click on something that takes no focus (empty space): relatedTarget is null', () => {
    it('ends the edit: a value typed on the blank line becomes a row and is counted', async () => {
      const { grid, press, input, body, render } = await setup();
      grid.focusLast();
      await press('Home');
      await press('Y');
      expect(grid.rows()).toHaveLength(2); // still a draft while its editor is open
      input().blur(); // focus goes to <body>: focusout with relatedTarget null
      await render();
      expect(input()).toBeNull();
      expect(grid.rows()).toHaveLength(3);
      expect(grid.saveObj().add[0]).toMatchObject({ code: 'Y' });
      expect(body()).toHaveLength(4); // and a new blank line below it
    });

    it('ends the edit of an existing row too, keeping the value', async () => {
      const { press, input, write, render, grid } = await setup();
      await press('Enter');
      await write('4');
      input().blur();
      await render();
      expect(input()).toBeNull();
      expect(grid.rows()[0]).toMatchObject({ qty: 4, total: 20 });
    });

    it('keeps the cell open when the window or tab lost the focus (the user comes back to it)', async () => {
      const { grid, press, input, render } = await setup();
      const hasFocus = vi.spyOn(document, 'hasFocus').mockReturnValue(false);
      try {
        grid.focusLast();
        await press('Home');
        await press('Y');
        input().blur();
        await render();
        expect(input()).not.toBeNull();
        expect(grid.rows()).toHaveLength(2);
      } finally { hasFocus.mockRestore(); }
    });
  });

  it('inserts below, deletes and restores both new and modified rows by key', async () => {
    const { grid, press, input, write } = await setup();
    const ctrlKey = true;
    await press('Insert', { ctrlKey });
    expect(input()).toBeTruthy();
    await write('C');
    await press('Enter');
    expect(grid.rows()[1]['code']).toBe('C');
    await press('Delete', { ctrlKey });
    expect(grid.dirty()).toBe(false);
    await press('z', { ctrlKey });
    expect(grid.rows()[1]['code']).toBe('C');
    grid.focusFirst();
    grid.setCell(7, 'qty', 7);
    await press('Delete', { ctrlKey });
    expect(grid.saveObj().delete).toEqual([rows[0]]);
    await press('z', { ctrlKey });
    expect(grid.saveObj().update[0]['qty']).toBe(7);
  });

  it('recomputes context and resets after acceptSaved or a new rows reference', async () => {
    const { grid, f, render } = await setup();
    f.componentRef.setInput('context', { rate: 8 });
    await render();
    expect(grid.saveObj().update.map(r => r['total'])).toEqual([8, 16]);
    grid.acceptSaved([{ ...rows[1], total: 16 }]);
    await render();
    expect(grid.dirty()).toBe(false);
    expect(grid.rows()).toHaveLength(1);
    grid.setCell(2, 'qty', 4);
    f.componentRef.setInput('rows', [...rows]);
    await render();
    expect(grid.rows()).toEqual(rows);
    expect(grid.dirty()).toBe(false);
  });

  it('keeps typed values when the parent passes a new def object with the same structure', async () => {
    const { grid, f, render, press, write } = await setup();
    await press('Enter');
    await write('9');
    // A template recomputing its def (e.g. a computed() that returns a fresh object) must not drop edits.
    f.componentRef.setInput('def', { ...def, columns: def.columns.map(c => ({ ...c })) });
    await render();
    expect(grid.rows()[0]['qty']).toBe(9);
    expect(grid.dirty()).toBe(true);
    expect(grid.saveObj().update).toEqual([{ ...rows[0], qty: 9, total: 45 }]);
  });

  it('reloads when the def structure changes (a column removed)', async () => {
    const { grid, f, render } = await setup();
    grid.setCell(7, 'qty', 9);
    f.componentRef.setInput('def', { ...def, columns: def.columns.filter(c => c.field !== 'note') });
    await render();
    expect(grid.dirty()).toBe(false);
    expect(grid.rows()[0]['qty']).toBe(1);
  });

  it('rebuilds exactly one row view model per cell write (promoting the blank row adds one)', async () => {
    const { grid, f, render } = await setup();
    const many = Array.from({ length: 50 }, (_, i) => ({ id: i + 1, code: `C${i}`, qty: 1, total: 5, note: '' }));
    f.componentRef.setInput('rows', many);
    await render();
    const builds = () => (grid as unknown as { viewBuilds: number }).viewBuilds;
    const before = builds();
    grid.setCell(10, 'qty', 4);
    await render();
    expect(builds() - before).toBe(1);

    const blank = grid['editing'].trailing()!;
    const beforePromote = builds();
    grid.setCell(blank, 'code', 'NEW');
    await render();
    // The promoted row itself + the new trailing blank row.
    expect(builds() - beforePromote).toBe(2);
  });

  it('routes by payload index even after sorting', async () => {
    const { grid, f, render, root } = await setup();
    const parts = new CfScreenParts({ lines: () => grid });
    grid.setCell(7, 'qty', 8);
    grid.query.set({ ...grid.query(), sort: [{ field: 'code', dir: 'asc' }] });
    const messages = parts.routeMessages([{ field: 'lines.update[0].qty', displayType: 'INLINE', text: 'Rejected', code: 'ERR' }]);
    f.componentRef.setInput('serverErrors', new Map(messages.parts['lines'].map(m => [m.field!, m])));
    await render();
    expect(grid.cellErrors().get(cellKey(7, 'qty'))).toBe('Rejected');
    expect(root.querySelector('tbody tr:nth-child(2) .is-error')?.getAttribute('data-cf-row')).toBe('7');
    expect(parts.submitAll()).toBe(false);
  });

  it('clears a server error once that cell value changes, and only that one', async () => {
    const { grid, f, render } = await setup();
    f.componentRef.setInput('serverErrors', new Map([[cellKey(7, 'qty'), 'Too much'], [cellKey(2, 'note'), 'Bad note']]));
    await render();
    expect(grid.cellErrors().size).toBe(2);
    grid.setCell(2, 'qty', 5); // another cell of a row with an error
    await render();
    expect(grid.cellErrors().size).toBe(2);
    grid.setCell(7, 'qty', 3);
    await render();
    expect(grid.cellErrors().has(cellKey(7, 'qty'))).toBe(false);
    expect(grid.cellErrors().get(cellKey(2, 'note'))).toBe('Bad note');
    grid.setCell(7, 'qty', 1); // back to the rejected value: the server said no to it
    await render();
    expect(grid.cellErrors().get(cellKey(7, 'qty'))).toBe('Too much');
  });

  it('never mounts an editor or trailing row in Detail', async () => {
    const { grid, press, input, body } = await setup('Detail');
    await press('Enter');
    await press('F2');
    await press('x');
    expect(input()).toBeNull();
    expect(body()).toHaveLength(2);
    expect(grid.setCell(7, 'qty', 6).ok).toBe(false);
  });
});

describe('rows added and removed by the screen', () => {
  it('allowAdd: false still takes a row from the screen itself, but from no one else', async () => {
    const { f, grid, body, press, render } = await setup();
    f.componentRef.setInput('def', { ...def, allowAdd: false });
    await render();
    expect(body()).toHaveLength(2); // no trailing blank row

    expect(grid.addRow({ code: 'C', qty: 1 })).toBeUndefined();
    expect(grid.addRow({ code: 'C', qty: 1 }, 'barcode')).toBeUndefined();
    grid.focusFirst();
    await press('Insert', { ctrlKey: true });
    expect(grid.rows()).toHaveLength(2);

    const key = grid.addRow({ code: 'C', qty: 1 }, 'system');
    await render();
    expect(key).toBeDefined();
    expect(grid.rows().map((r) => r['code'])).toEqual(['B', 'A', 'C']);
  });

  it('deleteRow ends an open edit, removes the row, and Ctrl+Z brings it back', async () => {
    const { grid, press, render } = await setup();
    await press('Enter'); // editing row 7
    expect(grid.deleteRow(7)).toBe(true);
    await render();
    expect(grid.rows().map((r) => r['id'])).toEqual([2]);
    grid.focusFirst();
    await press('z', { ctrlKey: true, code: 'KeyZ' });
    expect(grid.rows().map((r) => r['id'])).toEqual([7, 2]);
  });
});
