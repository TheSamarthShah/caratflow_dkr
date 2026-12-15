import { describe, expect, it } from 'vitest';
import { FieldDef } from '../models/field';
import { GridColumnDef } from '../models/grid';
import { evaluateCondition, minAccess, resolveFieldState, resolveGridCellState } from './field-state';

const field = (extra: Partial<FieldDef> = {}): FieldDef => ({ name: 'f', label: 'F', type: 'text', ...extra });

describe('resolveFieldState (design §2)', () => {
  it('defaults to editable, visible, not required', () => {
    expect(resolveFieldState(field(), 'Add', {})).toEqual({ access: 'edit', visible: true, editable: true, required: false, reason: null });
  });

  it('Detail mode is read-only but still visible', () => {
    expect(resolveFieldState(field(), 'Detail', {})).toMatchObject({ access: 'read', visible: true, editable: false, reason: 'detailMode' });
  });

  it('primary key: editable in Add, locked in Edit', () => {
    expect(resolveFieldState(field({ key: 'primary' }), 'Add', {}).editable).toBe(true);
    expect(resolveFieldState(field({ key: 'primary' }), 'Edit', {}).reason).toBe('primaryKey');
  });

  it('auto key is read-only and never required in Add/Copy, and read-only in Edit', () => {
    const auto = field({ key: 'auto', required: true });
    expect(resolveFieldState(auto, 'Copy', {})).toMatchObject({ editable: false, required: false, reason: 'autoKey' });
    expect(resolveFieldState(auto, 'Add', {}).reason).toBe('autoKey');
    expect(resolveFieldState(auto, 'Edit', {})).toMatchObject({ editable: false, required: true, reason: 'autoKey' });
  });

  it('modes cap access per mode: { Edit: "read" } = cannot change after create', () => {
    const f = field({ modes: { Edit: 'read' } });
    expect(resolveFieldState(f, 'Add', {}).editable).toBe(true);
    expect(resolveFieldState(f, 'Edit', {})).toMatchObject({ editable: false, reason: 'modeCap' });
  });

  it('def.access read/hidden applies when no rule fires', () => {
    expect(resolveFieldState(field({ access: 'read' }), 'Add', {}).reason).toBe('access');
    expect(resolveFieldState(field({ access: 'hidden' }), 'Add', {})).toMatchObject({ visible: false, required: false });
  });

  it('required is enforced on read-only lookup-filled fields', () => {
    expect(resolveFieldState(field({ access: 'read', required: true }), 'Add', {}).required).toBe(true);
  });

  describe('rules decide, modes and structure cap', () => {
    const reveal = field({ access: 'hidden', rules: [{ when: { field: 'type', in: ['B2B'] }, then: { access: 'edit' } }] });

    it('a fired rule replaces def.access: hidden + rule edit reveals the field', () => {
      expect(resolveFieldState(reveal, 'Add', { type: 'B2C' }).visible).toBe(false);
      expect(resolveFieldState(reveal, 'Add', { type: 'B2B' }).editable).toBe(true);
    });

    it('a rule can enable a read field, but never beyond a key or mode cap', () => {
      const enable = { rules: [{ when: { field: 'x', in: [1] }, then: { access: 'edit' as const } }] };
      expect(resolveFieldState(field({ access: 'read', ...enable }), 'Add', { x: 1 }).editable).toBe(true);
      expect(resolveFieldState(field({ key: 'primary', ...enable }), 'Edit', { x: 1 }).reason).toBe('primaryKey');
      expect(resolveFieldState(field({ modes: { Add: 'hidden' }, ...enable }), 'Add', { x: 1 })).toMatchObject({
        visible: false,
        reason: 'modeCap',
      });
      expect(resolveFieldState(field({ access: 'read', ...enable }), 'Detail', { x: 1 }).reason).toBe('detailMode');
    });

    it('when several rules fire, the most restrictive access wins (hide beats show, read beats edit)', () => {
      const f = field({
        rules: [
          { when: { field: 'a', in: [1] }, then: { access: 'edit' } },
          { when: { field: 'b', in: ['Y'] }, then: { access: 'hidden' } },
        ],
      });
      expect(resolveFieldState(f, 'Add', { a: '1', b: 'Y' })).toMatchObject({ visible: false, reason: 'rule' });
      expect(resolveFieldState(f, 'Add', { a: 1, b: 'N' }).editable).toBe(true);
    });

    it('a hidden-by-rule field reports "rule" even in Detail mode', () => {
      const f = field({ rules: [{ when: { field: 'a', empty: true }, then: { access: 'hidden' } }] });
      expect(resolveFieldState(f, 'Detail', {}).reason).toBe('rule');
    });

    it('required: def.required OR any fired rule says so (rules on the TARGET field)', () => {
      const gstin = field({ name: 'gstin', rules: [{ when: { field: 'type', in: ['B2B', 'EXPORT'] }, then: { required: true } }] });
      expect(resolveFieldState(gstin, 'Add', { type: 'EXPORT' }).required).toBe(true);
      expect(resolveFieldState(gstin, 'Add', { type: 'B2C' }).required).toBe(false);
      expect(resolveFieldState(gstin, 'Detail', { type: 'EXPORT' }).required).toBe(false);
    });

    it('a rule that only sets required does not touch access', () => {
      const f = field({ access: 'read', rules: [{ when: { field: 'x' }, then: { required: true } }] });
      expect(resolveFieldState(f, 'Add', { x: 'set' })).toMatchObject({ editable: false, reason: 'access', required: true });
    });
  });

  it('minAccess orders hidden < read < edit', () => {
    expect(minAccess('edit', 'read')).toBe('read');
    expect(minAccess('hidden', 'read')).toBe('hidden');
    expect(minAccess('edit', 'edit')).toBe('edit');
  });
});

describe('evaluateCondition', () => {
  it('in / notIn compare loosely (AI and DOM give strings)', () => {
    expect(evaluateCondition({ field: 'a', in: [1, 2] }, { a: '2' })).toBe(true);
    expect(evaluateCondition({ field: 'a', in: [true] }, { a: 'true' })).toBe(true);
    expect(evaluateCondition({ field: 'a', notIn: ['X'] }, { a: 'X' })).toBe(false);
    expect(evaluateCondition({ field: 'a', notIn: ['X'] }, { a: 'Y' })).toBe(true);
  });

  it('empty, and a bare { field } meaning "has a value"', () => {
    expect(evaluateCondition({ field: 'a', empty: true }, { a: '  ' })).toBe(true);
    expect(evaluateCondition({ field: 'a', empty: false }, { a: 0 })).toBe(true);
    expect(evaluateCondition({ field: 'a' }, { a: [] })).toBe(false);
    expect(evaluateCondition({ field: 'a' }, { a: 'x' })).toBe(true);
  });

  it('several predicates on one condition must all hold', () => {
    expect(evaluateCondition({ field: 'a', in: ['A', 'B'], notIn: ['B'] }, { a: 'B' })).toBe(false);
  });

  it('all / any nest', () => {
    const c = { any: [{ field: 'type', in: ['EXPORT'] }, { all: [{ field: 'type', in: ['B2B'] }, { field: 'state', notIn: ['KA'] }] }] };
    expect(evaluateCondition(c, { type: 'EXPORT' })).toBe(true);
    expect(evaluateCondition(c, { type: 'B2B', state: 'MH' })).toBe(true);
    expect(evaluateCondition(c, { type: 'B2B', state: 'KA' })).toBe(false);
  });
});

describe('resolveGridCellState', () => {
  const col = (extra: Partial<GridColumnDef> = {}): GridColumnDef => ({ field: 'g', ...extra });
  const grid = { editable: true };

  it('is opt-in editable: no column flag or a read-only grid → read with reason "access"', () => {
    expect(resolveGridCellState(field(), col(), grid, 'Edit', false, {})).toMatchObject({ editable: false, reason: 'access' });
    expect(resolveGridCellState(field(), col({ editable: true }), { editable: false }, 'Edit', false, {}).reason).toBe('access');
    expect(resolveGridCellState(field(), col({ editable: true }), grid, 'Edit', false, {}).editable).toBe(true);
  });

  it('a primary key is editable only on new rows', () => {
    const key = field({ key: 'primary' });
    expect(resolveGridCellState(key, col({ editable: true }), grid, 'Edit', false, {}).reason).toBe('primaryKey');
    expect(resolveGridCellState(key, col({ editable: true }), grid, 'Edit', true, {}).editable).toBe(true);
  });

  it('judges each row as a record: modes { Edit: read } locks saved rows only', () => {
    const f = field({ modes: { Edit: 'read' } });
    expect(resolveGridCellState(f, col({ editable: true }), grid, 'Edit', true, {}).editable).toBe(true);
    expect(resolveGridCellState(f, col({ editable: true }), grid, 'Add', false, {}).reason).toBe('modeCap');
  });

  it('Detail mode locks every cell; a field with no column is hidden', () => {
    expect(resolveGridCellState(field(), col({ editable: true }), grid, 'Detail', true, {}).reason).toBe('detailMode');
    expect(resolveGridCellState(field({ required: true }), undefined, grid, 'Edit', true, {})).toMatchObject({ visible: false, required: false });
  });

  it('rules see the row values', () => {
    const f = field({ access: 'hidden', rules: [{ when: { field: 'kind', in: ['S'] }, then: { access: 'edit' } }] });
    expect(resolveGridCellState(f, col({ editable: true }), grid, 'Edit', true, { kind: 'S' }).editable).toBe(true);
    expect(resolveGridCellState(f, col({ editable: true }), grid, 'Edit', true, { kind: 'X' }).visible).toBe(false);
  });
});
