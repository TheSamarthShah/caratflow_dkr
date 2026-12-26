import { TestBed } from '@angular/core/testing';
import { ColumnFilter, GridDef, GridQuery, provideCfFormatters } from '@cf/ui/core';
import { lookupClearPatch, lookupPatch, provideCfBuiltIns } from '@cf/ui/editors';
import { describe, expect, it, vi } from 'vitest';
import { CfGrid } from './cf-grid';
import { gridTotals, queryRows } from './grid-query';

const def: GridDef = {
  entity: { name: 'sample', rowKey: 'id', fields: [
    { name: 'name', type: 'text', label: 'NAME' },
    { name: 'amount', type: 'number', label: 'AMOUNT', scale: 2 },
    { name: 'day', type: 'date', label: 'DAY' },
    { name: 'rate', type: 'select', label: 'RATE', scale: 2, options: [{ code: 10, label: 'TEN' }] },
    { name: 'ref', type: 'lookup', label: 'REF', storage: 'number',
      lookup: { id: 'ref', valueField: 'id', displayField: 'title', textField: 'caption' } },
  ] },
  columns: [{ field: 'name' }, { field: 'amount', summary: 'sum' }, { field: 'day' },
    { field: 'rate', summary: 'weightedAvg', summaryWeight: 'amount' }, { field: 'ref' }],
  totals: true,
};
const rows = [
  { id: 9, name: 'Alpha', amount: '0.1', day: '2026-01-31', rate: 10, ref: 1, caption: 'Red' },
  { id: 3, name: 'Alpine', amount: '0.2', day: '2026-02-01', rate: 20, ref: 2, caption: 'Blue' },
  { id: 5, name: '', amount: '12.005', day: '2025-06-01', rate: 10, ref: 3, caption: 'Yellow' },
];
const initial: GridQuery = { filters: {}, sort: [], match: 'all', page: null };

describe('local query', () => {
  const cases: [string, ColumnFilter, number[]][] = [
    ['name', { op: 'contains', value: 'LP' }, [9, 3]],
    ['name', { op: 'startsWith', value: 'alpi' }, [3]],
    ['name', { op: 'endsWith', value: 'ha' }, [9]],
    ['name', { op: 'empty' }, [5]],
    ['name', { op: 'ne', value: 'ALPHA' }, [3]],
    ['name', { op: 'between', value: 'ALPHA', value2: 'alpha' }, [9]],
    ['amount', { op: 'eq', value: '0.10' }, [9]],
    ['amount', { op: 'gt', value: 2 }, [5]],
    ['amount', { op: 'lt', value: '0.2' }, [9]],
    ['amount', { op: 'between', value: '0.10', value2: '0.2' }, [9, 3]],
    ['day', { op: 'between', value: '2026-01-31', value2: '2026-02-01' }, [9, 3]],
    ['day', { op: 'gt', value: '2026-01-31' }, [3]],
    ['rate', { op: 'in', value: ['10'] }, [9, 5]],
    ['ref', { op: 'eq', value: 'blue' }, [3]],
  ];
  it.each(cases)('filters %s with %j', (field, filter, ids) => {
    expect(queryRows(rows, def, { ...initial, filters: { [field]: filter } }).rows.map(r => r.id)).toEqual(ids);
  });

  it('matches any or all before stable multi-sort and paging', () => {
    const query: GridQuery = { match: 'any', filters: {
      rate: { op: 'in', value: [10] }, amount: { op: 'gt', value: 0.1 },
    }, sort: [{ field: 'rate', dir: 'asc' }, { field: 'amount', dir: 'desc' }], page: { index: 1, size: 1 } };
    expect(queryRows(rows, def, query)).toEqual({ total: 3, rows: [rows[0]] });
    expect(queryRows(rows, def, { ...query, page: null, match: 'all' })).toEqual({ total: 1, rows: [rows[2]] });
  });

  it('rounds only the final sum and weighted mean, with no binary drift or zero division', () => {
    expect(gridTotals(rows.slice(0, 2), def)).toEqual({ amount: '0.30', rate: '16.67' });
    expect(gridTotals(rows, def)['amount']).toBe('12.31');
    expect(gridTotals([{ amount: '-1.005' }], def)).toEqual({ amount: '-1.01', rate: null });
    expect(gridTotals([{ amount: 0, rate: 20 }], def)['rate']).toBeNull();
    expect(gridTotals([{ amount: '9007199254740993.01' }, { amount: '0.09' }], def)['amount'])
      .toBe('9007199254740993.10');
  });

  it('keeps explicit display text synchronized on lookup pick and clear', () => {
    const lookup = def.entity.fields[4].lookup!;
    expect(lookupPatch('ref', lookup, { id: 2, title: 'Blue' })).toEqual({ ref: 2, caption: 'Blue' });
    expect(lookupClearPatch('ref', lookup)).toEqual({ ref: null, caption: null });
  });
});

function setup(overrides: Partial<GridDef> = {}, query = initial) {
  const format = vi.fn((v: unknown) => String(v));
  TestBed.configureTestingModule({ providers: [provideCfBuiltIns(), provideCfFormatters({ text: format })] });
  const fixture = TestBed.createComponent(CfGrid);
  const grid = fixture.componentInstance;
  fixture.componentRef.setInput('def', { ...def, ...overrides });
  fixture.componentRef.setInput('rows', rows);
  fixture.componentRef.setInput('query', query);
  fixture.detectChanges();
  const root = fixture.nativeElement as HTMLElement;
  const key = (key: string, options: KeyboardEventInit = {}) => {
    document.activeElement!.dispatchEvent(new KeyboardEvent('keydown', { key, bubbles: true, ...options }));
    fixture.detectChanges();
  };
  return { fixture, grid, root, key, format };
}

describe('CfGrid', () => {
  it('shows lookup text and filtered totals across pages, reusing cached row text', () => {
    const { fixture, grid, root, format } = setup({}, { ...initial, page: { size: 1, index: 0 },
      filters: { name: { op: 'contains', value: 'al' } } });
    expect(root.querySelector('tbody')?.textContent).toContain('Red');
    expect(root.querySelector('tfoot')?.textContent).toContain('16.67');
    expect(grid.describe()).toMatchObject({ visibleRowCount: 1, totals: { amount: '0.30' } });
    grid.query.set({ ...grid.query(), page: { index: 1, size: 1 } });
    fixture.detectChanges();
    expect(root.querySelector('tbody')?.textContent).toContain('Blue');
    fixture.componentRef.setInput('rows', [...rows]);
    grid.query.set({ ...grid.query(), page: { index: 0, size: 1 } });
    fixture.detectChanges();
    expect(format).toHaveBeenCalledTimes(2);
  });

  it('a text column aligned to the end has its heading there too', () => {
    const fields = def.entity.fields.map((f) => (f.name === 'name' ? { ...f, align: 'end' as const } : f));
    const { root } = setup({ entity: { ...def.entity, fields } });
    const head = (name: string) => root.querySelector(`thead th[data-cf-field="${name}"]`)!.classList;
    expect(head('name')).toContain('cf-col--end');
    expect(head('day')).not.toContain('cf-col--end');
    expect(head('amount')).toContain('cf-num');
  });

  it('activates a row on double-click when the grid is read-only (a master list opens it)', () => {
    const { grid, root } = setup({ paging: false });
    const activate = vi.fn();
    grid.rowActivated.subscribe(activate);
    root.querySelector('tbody tr:first-child td[data-cf-field="name"]')!.dispatchEvent(new MouseEvent('dblclick', { bubbles: true }));
    expect(activate).toHaveBeenCalledWith(rows[0]);
  });

  it('leaves Ctrl+Enter to the screen (Run): no activation, not consumed', () => {
    const { grid } = setup({ paging: false });
    const activate = vi.fn();
    grid.rowActivated.subscribe(activate);
    expect(grid.focusFirst()).toBe(true);
    const event = new KeyboardEvent('keydown', { key: 'Enter', ctrlKey: true, bubbles: true, cancelable: true });
    document.activeElement!.dispatchEvent(event);
    expect(activate).not.toHaveBeenCalled();
    expect(event.defaultPrevented).toBe(false);
  });

  it('roves through body and header, cycles sort, activates, selects by key and exits', () => {
    const { grid, root, key } = setup({ selection: 'multiple', paging: false });
    const activate = vi.fn(), start = vi.fn(), end = vi.fn();
    grid.rowActivated.subscribe(activate);
    grid.exitStart.subscribe(start);
    grid.exitEnd.subscribe(end);
    expect(grid.focusFirst()).toBe(true);
    key('ArrowRight');
    key('ArrowUp');
    expect(document.activeElement).toBe(root.querySelector('th[data-cf-field="name"]'));
    key('Enter');
    key('ArrowRight');
    key('Enter', { shiftKey: true });
    expect(grid.query().sort).toEqual([{ field: 'name', dir: 'asc' }, { field: 'amount', dir: 'asc' }]);
    key('Enter');
    expect(document.activeElement?.getAttribute('aria-sort')).toBe('descending');
    key('Enter');
    expect(grid.query().sort).toEqual([]);
    key('ArrowDown');
    key(' ');
    key('Enter');
    expect(grid.selected()).toEqual([9]);
    expect(activate).toHaveBeenCalledWith(rows[0]);
    key('PageDown');
    key('End');
    expect(document.activeElement?.getAttribute('data-cf-field')).toBe('ref');
    key('Home');
    key('PageUp');
    expect(root.querySelectorAll('table [tabindex="0"]')).toHaveLength(1);
    expect(document.activeElement).toBe(root.querySelector('table [tabindex="0"]'));
    key('Tab');
    key('Tab', { shiftKey: true });
    expect(start).toHaveBeenCalledOnce();
    expect(end).toHaveBeenCalledOnce();
    expect(grid.focusLast()).toBe(true);
    expect(document.activeElement).toBe(root.querySelector('tbody tr:last-child td:last-child'));
  });

  it('keeps action buttons outside the tab order and emits the original row', () => {
    const { grid, root, key } = setup({ rowActions: ['open', 'archive'], showRowNumbers: true });
    const action = vi.fn();
    grid.rowAction.subscribe(action);
    grid.focusLast();
    key('ArrowRight');
    key('ArrowRight');
    const button = root.querySelector<HTMLButtonElement>('tbody tr:last-child [data-cf-action="archive"]')!;
    expect(document.activeElement).toBe(button);
    expect(button.tabIndex).toBe(-1);
    button.click();
    expect(action).toHaveBeenCalledWith({ action: 'archive', row: rows[2] });
  });

  it('keeps the filter open on Tab, so the operator and a second value can be reached; Escape closes it', async () => {
    const { fixture, root } = setup({ paging: false });
    root.querySelector<HTMLButtonElement>('[data-cf-action="filter"]')!.click();
    await fixture.whenStable();
    const press = async (key: string, keyCode: number) => {
      document.querySelector('cf-grid-filter input[matInput]')!
        .dispatchEvent(new KeyboardEvent('keydown', { key, keyCode, bubbles: true, cancelable: true }));
      await fixture.whenStable();
    };
    await press('Tab', 9);
    expect(document.querySelector('cf-grid-filter')).not.toBeNull();
    await press('Escape', 27);
    await vi.waitFor(() => expect(document.querySelector('cf-grid-filter')).toBeNull());
  });

  it('opens a filter from the header and applies it without sorting', async () => {
    const { grid, key, fixture } = setup();
    grid.focusFirst();
    key('ArrowUp');
    key('ArrowDown', { altKey: true });
    await fixture.whenStable();
    const field = document.querySelector<HTMLInputElement>('cf-grid-filter input[matInput]')!;
    field.value = 'pine';
    field.dispatchEvent(new Event('input'));
    fixture.detectChanges();
    document.querySelector<HTMLButtonElement>('[data-cf-action="apply"]')!.click();
    fixture.detectChanges();
    expect(grid.describe().visibleRowCount).toBe(1);
    expect(grid.query().sort).toEqual([]);
  });

  it('debounces server typing and avoids a duplicate query on Apply', async () => {
    const { grid, fixture, root } = setup({ data: 'server' });
    const change = vi.fn();
    grid.query.subscribe(change);
    root.querySelector<HTMLButtonElement>('[data-cf-action="filter"]')!.click();
    fixture.detectChanges();
    await fixture.whenStable();
    const field = document.querySelector<HTMLInputElement>('cf-grid-filter input[matInput]')!;
    vi.useFakeTimers();
    try {
      for (const term of ['a', 'al']) {
        field.value = term;
        field.dispatchEvent(new Event('input'));
        vi.advanceTimersByTime(200);
        expect(change).not.toHaveBeenCalled();
      }
      vi.advanceTimersByTime(100);
      expect(grid.query().filters['name']).toEqual({ op: 'contains', value: 'al' });
    } finally {
      vi.useRealTimers();
    }
    fixture.detectChanges();
    document.querySelector<HTMLButtonElement>('[data-cf-action="apply"]')!.click();
    expect(change).toHaveBeenCalledOnce();
  });

  it('emits server queries without local filtering, sorting, slicing or totals', () => {
    const { grid, root, fixture } = setup({ data: 'server' }, { ...initial, page: { index: 3, size: 1 },
      filters: { name: { op: 'empty' } } });
    const change = vi.fn();
    grid.query.subscribe(change);
    root.querySelector<HTMLElement>('th[data-cf-field="name"]')!.click();
    fixture.detectChanges();
    expect(change).toHaveBeenCalledWith(expect.objectContaining({ page: { index: 0, size: 1 }, sort: [{ field: 'name', dir: 'asc' }] }));
    expect(root.querySelectorAll('tbody tr')).toHaveLength(3);
    expect(root.querySelector('tbody td')?.textContent).toContain('Alpha');
    expect(root.querySelector('tfoot')?.textContent).toBeFalsy();
    fixture.componentRef.setInput('totals', { amount: '1234567.8' });
    fixture.detectChanges();
    expect(root.querySelector('tfoot')?.textContent).toContain('12,34,567.80');
  });
});
