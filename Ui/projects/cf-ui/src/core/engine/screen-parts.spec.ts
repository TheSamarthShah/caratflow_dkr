import { computed, signal } from '@angular/core';
import { describe, expect, it, vi } from 'vitest';
import { FieldMessage } from '../models/message';
import { CfFormApi, CfGridApi, CfPart, CfPartError } from '../models/screen';
import { cellKey } from './grid-change-tracker';
import { CfScreenParts } from './screen-parts';

/** A form part with just enough behaviour for the coordinator. */
function fakeForm(value: Record<string, unknown> = {}) {
  const valid = signal(true);
  const dirty = signal(false);
  const errors = signal<readonly CfPartError[]>([]);
  const part: CfFormApi = {
    valid,
    dirty,
    errors,
    value: signal(value),
    modified: signal(new Set<string>()),
    describe: () => ({ kind: 'form' }),
    submit: vi.fn(() => valid()),
    focusFirst: vi.fn(() => true),
    focusLast: vi.fn(() => true),
    focusField: vi.fn(() => true),
    set: vi.fn(() => ({ ok: true, changed: [], rejected: [] })),
  };
  return Object.assign(part, { validSig: valid, dirtySig: dirty, errorsSig: errors });
}

type Line = Record<string, unknown>;

/** A grid part: rows with temp keys for new rows, exactly like GridChangeTracker. */
function fakeGrid() {
  const added: Line = { lineId: null, fineWt: 1 };
  const updated: Line = { lineId: 7, fineWt: 2 };
  const deleted: Line = { lineId: 9, fineWt: 3 };
  const keys = new Map<Line, string | number>([[added, '_new_1'], [updated, 7], [deleted, 9]]);
  const part: CfGridApi<Line> = {
    valid: signal(true),
    dirty: signal(true),
    errors: signal([]),
    describe: () => ({ kind: 'grid' }),
    submit: vi.fn(() => true),
    focusFirst: vi.fn(() => true),
    focusLast: vi.fn(() => true),
    focusFirstError: vi.fn(() => false),
    saveObj: signal({ add: [added], update: [updated], delete: [deleted] }),
    rows: signal([added, updated]),
    cellErrors: signal(new Map()),
    acceptSaved: vi.fn(),
    setCell: vi.fn(() => ({ ok: true, changed: [], rejected: [] })),
    keyOf: (row) => keys.get(row),
  };
  return part;
}

const inline = (field: string, text = 'bad'): FieldMessage => ({ code: 'X', text, field, displayType: 'INLINE' });

describe('CfScreenParts', () => {
  it('reads parts lazily: constructing it with unresolved viewChild queries is safe', () => {
    // Like viewChild.required before the view exists: reading throws.
    const notYet = () => {
      throw new Error('NG0951: child query result is required but no value is available');
    };
    const parts = new CfScreenParts({ header: notYet as () => CfPart });
    expect(parts.names).toEqual(['header']);
    expect(() => parts.valid()).toThrow(/NG0951/); // only reading the state needs the part
  });

  it('combines valid / dirty / errors across parts, in screen order', () => {
    const header = fakeForm();
    const details = fakeForm();
    const parts = new CfScreenParts({ header: () => header, details: () => details });
    expect(parts.valid()).toBe(true);
    expect(parts.dirty()).toBe(false);

    details.dirtySig.set(true);
    header.validSig.set(false);
    header.errorsSig.set([{ field: 'tagNo', label: 'Tag no.', text: 'Required' }]);
    details.errorsSig.set([{ field: 'remarks', label: 'Remarks', text: 'Too long' }]);

    expect(parts.valid()).toBe(false);
    expect(parts.dirty()).toBe(true);
    expect(parts.errors().map((e) => `${e.part}.${e.field}`)).toEqual(['header.tagNo', 'details.remarks']);
  });

  it('works with signals (viewChild) as well as functions, and stays reactive', () => {
    const a = fakeForm();
    const b = fakeForm();
    const current = signal<CfPart>(a);
    const parts = new CfScreenParts({ only: current });
    const valid = computed(() => parts.valid());
    expect(valid()).toBe(true);
    b.validSig.set(false);
    current.set(b); // e.g. an @if swapped the form
    expect(valid()).toBe(false);
  });

  it('submitAll() reveals errors in EVERY part, not only up to the first invalid one', () => {
    const header = fakeForm();
    const details = fakeForm();
    header.validSig.set(false);
    const parts = new CfScreenParts({ header: () => header, details: () => details });
    expect(parts.submitAll()).toBe(false);
    expect(header.submit).toHaveBeenCalled();
    expect(details.submit).toHaveBeenCalled();
  });

  it('flushAll() resolves part by part and stops at the first that fails (that part puts the cursor there)', async () => {
    const header = Object.assign(fakeForm(), { flush: vi.fn(async () => true) });
    const lines = Object.assign(fakeGrid(), { flush: vi.fn(async () => false) });
    const payments = Object.assign(fakeGrid(), { flush: vi.fn(async () => true) });
    const parts = new CfScreenParts({ header: () => header, lines: () => lines, payments: () => payments, plain: () => fakeForm() });
    expect(await parts.flushAll()).toBe(false);
    expect(header.flush).toHaveBeenCalledOnce();
    expect(lines.flush).toHaveBeenCalledOnce();
    expect(payments.flush).not.toHaveBeenCalled();

    lines.flush.mockResolvedValue(true);
    expect(await parts.flushAll()).toBe(true); // a part without flush() has nothing to resolve
    expect(payments.flush).toHaveBeenCalledOnce();
  });

  it('saveObj() collects one payload: form value, grid saveObj', () => {
    const parts = new CfScreenParts({ header: () => fakeForm({ tagNo: 'T1' }), lines: () => fakeGrid() });
    const payload = parts.saveObj();
    expect(payload.header).toEqual({ tagNo: 'T1' });
    expect(payload.lines).toMatchObject({ add: [{ fineWt: 1 }], update: [{ lineId: 7 }], delete: [{ lineId: 9 }] });
  });

  it('routes server messages per part; add/update/delete indexes map to row keys via saveObj order', () => {
    const parts = new CfScreenParts({ header: () => fakeForm(), lines: () => fakeGrid() });
    const toast: FieldMessage = { code: 'SAVED_PARTLY', text: 'Check the lines', displayType: 'TOAST' };
    const routed = parts.routeMessages([
      inline('header.gross_wt'),
      inline('lines.add[0].fineWt'),
      inline('lines.update[0].fineWt'),
      inline('lines.delete[0].lineId'),
      inline('lines.add[5].fineWt'), // no such row
      inline('payments.amount'), // no such part
      inline('grossWt'), // no part prefix
      toast,
    ]);
    expect(routed.parts['header']).toEqual([inline('gross_wt')]);
    expect(routed.parts['lines'].map((m) => m.field)).toEqual([
      cellKey('_new_1', 'fineWt'),
      cellKey(7, 'fineWt'),
      cellKey(9, 'lineId'),
    ]);
    expect(routed.screen.map((m) => m.field ?? m.code)).toEqual(['lines.add[5].fineWt', 'payments.amount', 'grossWt', 'SAVED_PARTLY']);
  });

  it('every part gets a list, even with no messages (so the template can always pass parts[name])', () => {
    const parts = new CfScreenParts({ header: () => fakeForm(), lines: () => fakeGrid() });
    expect(parts.routeMessages([])).toEqual({ parts: { header: [], lines: [] }, screen: [] });
  });

  it('F6 / Shift+F6 move between parts, wrap around, and skip parts with nothing to focus', () => {
    const header = fakeForm();
    const details = fakeForm();
    const totals = fakeForm();
    vi.mocked(details.focusFirst).mockReturnValue(false); // e.g. read-only
    const parts = new CfScreenParts({ header: () => header, details: () => details, totals: () => totals });

    expect(parts.focusNext('header')).toBe(true);
    expect(totals.focusFirst).toHaveBeenCalledTimes(1); // details skipped
    expect(parts.focusNext('totals')).toBe(true);
    expect(header.focusFirst).toHaveBeenCalledTimes(1); // wrapped
    expect(parts.focusPrev('header')).toBe(true);
    expect(totals.focusFirst).toHaveBeenCalledTimes(2);
    expect(parts.focusPart(2)).toBe(true);
    expect(parts.focusPart(9)).toBe(false);
  });
});
