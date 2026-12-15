import { signal } from '@angular/core';
import { describe, expect, it, vi } from 'vitest';
import { EntityDef, Mode } from '../models/field';
import { GridDef } from '../models/grid';
import { buildCalculationGraph } from './calculation-graph';
import { cellKey, GridChangeTracker } from './grid-change-tracker';

interface Line extends Record<string, unknown> {
  lineId: number | null;
  grossWt: number | null;
  stoneWt: number | null;
  netWt: number | null;
  note?: string | null;
  updatedAt?: string;
}

// rowKey is 'lineId', not 'id', to prove the tracker reads it from the entity.
const entity: EntityDef = {
  name: 'line',
  rowKey: 'lineId',
  rowVersion: 'updatedAt',
  fields: [
    { name: 'lineId', label: 'ID', type: 'number', key: 'auto' },
    { name: 'grossWt', label: 'GROSS', type: 'number', required: true, scale: 3 },
    { name: 'stoneWt', label: 'STONE', type: 'number', scale: 3, defaults: { add: 0 } },
    { name: 'netWt', label: 'NET', type: 'number', scale: 3, formula: 'grossWt - stoneWt' },
    { name: 'note', label: 'NOTE', type: 'text', required: true }, // no column: hidden, not validated here
    { name: 'updatedAt', label: 'VER', type: 'datetime' },
  ],
};

const def: GridDef = {
  entity,
  editable: true,
  columns: [
    { field: 'grossWt', editable: true },
    { field: 'stoneWt', editable: true },
    { field: 'netWt' }, // shown, not editable
  ],
};

const server: Line[] = [
  { lineId: 1, grossWt: 10, stoneWt: 0, netWt: 10, updatedAt: '2026-12-14T10:00:00.123456+00:00' },
  { lineId: 2, grossWt: 5, stoneWt: 1, netWt: 4, updatedAt: '2026-12-14T11:00:00.654321+00:00' },
];

const make = (mode: Mode = 'Edit', logError?: (e: unknown, c: string) => void) => {
  const modeSig = signal<Mode>(mode);
  const t = new GridChangeTracker<Line>({ def: () => def, mode: modeSig, logError });
  t.load(server);
  return Object.assign(t, { modeSig });
};

describe('GridChangeTracker', () => {
  it('excludes uncommitted drafts from rows, validation and payload even with defaults', () => {
    const t = make();
    const key = t.addRow({}, undefined, true);
    expect(t.commitDraft(key)).toBe(false);
    expect(t.isValid()).toBe(true);
    expect(t.hasChanges()).toBe(false);
    t.updateCell(key, 'grossWt', 0);
    expect(t.rows()).toHaveLength(2);
    expect(t.saveObj().add).toHaveLength(0);
    expect(t.commitDraft(key)).toBe(true);
    expect(t.saveObj().add).toEqual([expect.objectContaining({ grossWt: 0, netWt: 0 })]);
  });

  it('rolls back a multi-field pick and source without reverting unrelated edits', () => {
    const t = make();
    t.updateCell(1, 'grossWt', 12, 'ai');
    const restore = t.checkpoint(1);
    t.updateRow(1, { grossWt: 8, stoneWt: 2 }, 'lookup');
    t.updateCell(2, 'grossWt', 9);
    restore(new Set(['grossWt', 'stoneWt']));
    expect(t.rowOf(1)).toMatchObject({ grossWt: 12, stoneWt: server[0].stoneWt });
    expect(t.sourceOf(1, 'grossWt')).toBe('ai');
    expect(t.sourceOf(1, 'stoneWt')).toBeUndefined();
    expect(t.rowOf(2)?.grossWt).toBe(9);
  });

  it('keyboard undo keeps a temporary key and cannot cross a reload', () => {
    const t = make();
    const key = t.addRow({ grossWt: 3 });
    const restore = t.removeForUndo(key)!;
    expect(t.saveObj().add).toEqual([]);
    restore();
    expect(t.keyOf(t.saveObj().add[0])).toBe(key);
    const stale = t.removeForUndo(key)!;
    t.load(server);
    stale();
    expect(t.hasChanges()).toBe(false);
  });
  it('starts clean', () => {
    const t = make();
    expect(t.hasChanges()).toBe(false);
    expect(t.saveObj()).toEqual({ add: [], update: [], delete: [] });
  });

  it('edits recalculate the row exactly and mark only real changes dirty', () => {
    const t = make();
    t.updateCell(1, 'stoneWt', '0.1');
    t.updateCell(1, 'grossWt', '0.3');
    expect(t.rows()[0]).toMatchObject({ grossWt: 0.3, stoneWt: 0.1, netWt: 0.2 }); // not 0.19999999999999998
    expect(t.isCellDirty(1, 'stoneWt')).toBe(true);
    expect(t.isCellDirty(1, 'netWt')).toBe(true);
    expect(t.saveObj().update).toHaveLength(1);
    expect(t.saveObj().update[0].updatedAt).toBe(server[0].updatedAt); // row version passes through untouched

    t.updateRow(1, { grossWt: 10, stoneWt: 0 }); // back to the original values
    expect(t.hasChanges()).toBe(false); // diff-based, so no pointless UPDATE
  });

  it('refuses edits to locked cells for untrusted sources, and says why', () => {
    const t = make();
    expect(t.updateCell(1, 'netWt', 99, 'ai').rejected).toEqual([{ field: 'netWt', reason: 'access' }]);
    expect(t.updateCell(1, 'lineId', 7, 'ai').rejected).toEqual([{ field: 'lineId', reason: 'autoKey' }]);
    expect(t.updateCell(1, 'hacker', 1, 'ai').rejected).toEqual([{ field: 'hacker', reason: 'unknownField' }]);
    expect(t.updateCell(99, 'grossWt', 1).rejected).toEqual([{ field: 'grossWt', reason: 'unknownRow' }]);
    expect(t.hasChanges()).toBe(false);
  });

  it('Detail mode (from the screen) locks every cell and skips validation', () => {
    const t = make('Detail');
    expect(t.updateCell(1, 'grossWt', 1).rejected).toEqual([{ field: 'grossWt', reason: 'detailMode' }]);
    expect(t.stateOf(1, 'grossWt')?.editable).toBe(false);
    t.modeSig.set('Edit');
    expect(t.stateOf(1, 'grossWt')?.editable).toBe(true);
  });

  it('new rows get temp keys and defaults.add; deleting one simply drops it', () => {
    const t = make();
    const key = t.addRow({ grossWt: 3 });
    expect(key).toBe('_new_1');
    expect(t.rows()[2]).toMatchObject({ lineId: null, grossWt: 3, stoneWt: 0, netWt: 3 });
    expect(t.saveObj().add).toHaveLength(1);

    t.deleteRows([key]);
    expect(t.hasChanges()).toBe(false);
  });

  it('deleting an edited existing row sends the ORIGINAL row (original row version)', () => {
    const t = make();
    t.updateCell(2, 'grossWt', 6);
    t.deleteRows([2]);
    expect(t.saveObj()).toEqual({ add: [], update: [], delete: [server[1]] });

    expect(t.restoreDeleted(2)).toBe(true);
    expect(t.rows().map((r) => r.lineId)).toEqual([1, 2]);
    expect(t.hasChanges()).toBe(false);
  });

  it('keys cell errors by row key, not row position', () => {
    const t = make();
    const key = t.addRow({}, 0); // inserted at the top: every position shifts
    expect(t.cellErrors().get(cellKey(key, 'grossWt'))?.code).toBe('FIELD_REQUIRED');
    expect(t.cellErrors().has(cellKey(key, 'note'))).toBe(false); // no column → hidden → not validated
    expect(t.isValid()).toBe(false);
    expect(t.keyOf(t.rows()[0])).toBe(key);
  });

  it('onChange fires per cell with row key and source, also for calculated targets', () => {
    const t = make();
    const spy = vi.fn();
    t.onChange('netWt', spy);
    t.updateCell(2, 'grossWt', 6, 'scale');
    expect(spy).toHaveBeenCalledWith({ key: 2, field: 'netWt', value: 5, row: expect.objectContaining({ lineId: 2 }), source: 'system' });
  });

  it('a failing onChange handler is logged and does not undo the write', () => {
    const logError = vi.fn();
    const t = make('Edit', logError);
    t.onChange('grossWt', () => { throw new Error('boom'); });
    t.updateCell(1, 'grossWt', 11);
    expect(t.rows()[0].grossWt).toBe(11);
    expect(logError).toHaveBeenCalledWith(expect.any(Error), 'GridChangeTracker.onChange(grossWt)');
  });

  it('confirm() turns a scale/AI cell into a user cell', () => {
    const t = make();
    t.updateCell(1, 'grossWt', 11, 'scale');
    expect(t.sourceOf(1, 'grossWt')).toBe('scale');
    t.confirm(1, 'grossWt');
    expect(t.sourceOf(1, 'grossWt')).toBe('user');
  });

  it('revertAll restores the loaded state in order', () => {
    const t = make();
    t.updateCell(1, 'grossWt', 11);
    t.deleteRows([2]);
    t.addRow({ grossWt: 1 });
    t.revertAll();
    expect(t.rows()).toEqual(server);
    expect(t.hasChanges()).toBe(false);
  });

  it('rejects loaded rows without the entity row key', () => {
    const t = new GridChangeTracker<Line>({ def: () => def, mode: () => 'Edit' });
    expect(() => t.load([{ lineId: null, grossWt: 1, stoneWt: 0, netWt: 1 }])).toThrow(/without 'lineId'/);
  });

  describe('context (ctx_ formulas)', () => {
    // A sale line: value = netWt × the header's rate. The rate lives in the header, not in the line.
    const valued: GridDef = {
      ...def,
      entity: {
        ...entity,
        fields: [...entity.fields, { name: 'value', label: 'VALUE', type: 'number', scale: 2, formula: 'netWt * ctx_rate' }],
      },
      columns: [...def.columns, { field: 'value' }],
    };
    const saved: Line[] = [{ lineId: 1, grossWt: 10, stoneWt: 0.5, netWt: 9.5, value: 61750, updatedAt: 'v1' }];

    it('formulas read context values with the ctx_ prefix', () => {
      const t = new GridChangeTracker<Line>({ def: () => valued, mode: () => 'Edit', context: { rate: 6500 } });
      const key = t.addRow({ grossWt: 2.345 });
      expect(t.rows().find((r) => t.keyOf(r) === key)).toMatchObject({ netWt: 2.345, value: 15242.5 });
      expect(t.rows()[0]).not.toHaveProperty('ctx_rate'); // context never leaks into the row / DTO
    });

    it('changing the context recomputes every row (saved rows become updates)', () => {
      const t = new GridChangeTracker<Line>({ def: () => valued, mode: () => 'Edit', context: { rate: 6500 } });
      t.load(saved);
      const newKey = t.addRow({ grossWt: 1 });
      const seen = vi.fn();
      t.onChange('value', seen);

      t.setContext({ rate: 6600 });
      expect(t.rows().map((r) => r['value'])).toEqual([62700, 6600]);
      expect(t.sourceOf(1, 'value')).toBe('system');
      expect(t.saveObj().update).toHaveLength(1);
      expect(seen).toHaveBeenCalledTimes(2);
      expect(t.rows().find((r) => t.keyOf(r) === newKey)).toMatchObject({ value: 6600 });

      seen.mockClear();
      t.setContext({ rate: 6600 }); // same value: nothing to do
      expect(seen).not.toHaveBeenCalled();
    });

    it('a ctx_ ref is an error for engines without context (FormEngine), so typos stay loud', () => {
      expect(() => buildCalculationGraph(valued.entity.fields)).toThrow(/unknown field\(s\): ctx_rate/);
      expect(buildCalculationGraph(valued.entity.fields, { allowContext: true }).fields.get('value')?.usesContext).toBe(true);
    });
  });

  it('keyOf finds new, updated and deleted rows from saveObj() (for message routing)', () => {
    const t = make();
    const newKey = t.addRow({ grossWt: 1 });
    t.updateCell(2, 'grossWt', 6);
    t.deleteRows([1]);
    const obj = t.saveObj();
    expect(t.keyOf(obj.add[0])).toBe(newKey);
    expect(t.keyOf(obj.update[0])).toBe(2);
    expect(t.keyOf(obj.delete[0])).toBe(1);
  });
});
