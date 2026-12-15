import { signal } from '@angular/core';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { EntityDef, Mode } from '../models/field';
import { FormLayout } from '../models/layout';
import { FieldMessage } from '../models/message';
import { FormEngine, FormEngineConfig } from './form-engine';

const entity: EntityDef = {
  name: 'item',
  rowKey: 'id',
  rowVersion: 'updatedAt',
  fields: [
    { name: 'id', label: 'ID', type: 'number', key: 'auto' }, // shown read-only; the server assigns it
    { name: 'tagNo', label: 'TAG_NO', type: 'text', key: 'primary', required: true },
    { name: 'partyId', label: 'PARTY', type: 'number', access: 'hidden' },
    {
      name: 'partyName', label: 'PARTY_NAME', type: 'lookup', access: 'read', required: true,
      lookup: { id: 'party', valueField: 'name', displayField: 'name', map: { partyId: 'id' } },
    },
    { name: 'grossWt', label: 'GROSS_WT', type: 'number', required: true, scale: 3, serverName: 'gross_wt' },
    { name: 'stoneWt', label: 'STONE_WT', type: 'number', scale: 3 },
    { name: 'netWt', label: 'NET_WT', type: 'number', access: 'read', scale: 3, formula: 'grossWt - stoneWt' },
    {
      name: 'purity', label: 'PURITY', type: 'select', defaults: { add: 'AU916', copy: { value: 'AU750' } },
      options: [{ code: 'AU916', label: '22K' }, { code: 'AU750', label: '18K' }],
    },
    { name: 'remarks', label: 'REMARKS', type: 'textarea', defaults: { copy: 'clear' } },
    { name: 'updatedAt', label: 'UPDATED_AT', type: 'datetime', access: 'hidden' },
  ],
};

const layout: FormLayout = {
  sections: [
    { fields: ['tagNo', 'partyName', 'stoneWt', 'grossWt'] },
    { fields: [{ name: 'netWt', span: 2 }, 'purity', 'remarks'] },
  ],
};

function setup(mode: Mode = 'Add', initial: Record<string, unknown> = {}, extra: Partial<FormEngineConfig> = {}) {
  const value = signal<Record<string, unknown>>({});
  const modeSig = signal<Mode>(mode);
  const messages = signal<FieldMessage[]>([]);
  const engine = new FormEngine({
    entity: signal(entity),
    layout: signal(layout),
    mode: modeSig,
    value,
    initial: signal(initial),
    messages,
    ...extra,
  });
  engine.reset();
  return { engine, value, modeSig, messages };
}

describe('FormEngine', () => {
  let ctx: ReturnType<typeof setup>;
  beforeEach(() => (ctx = setup()));

  it('Add mode applies defaults.add', () => {
    expect(ctx.value()).toMatchObject({ purity: 'AU916', tagNo: null, remarks: null });
  });

  it('Add mode keeps a provided prefill over the defaults', () => {
    const c = setup('Add', { purity: 'AU750', partyId: 7 });
    expect(c.value()).toMatchObject({ purity: 'AU750', partyId: 7 });
  });

  it('a typed value is normalized and recalculates downstream fields exactly', () => {
    const result = ctx.engine.setField('grossWt', '1,0.255', 'user'); // stray comma from fast typing
    ctx.engine.setField('stoneWt', '0.25');
    expect(result.ok).toBe(true);
    expect(ctx.value()['grossWt']).toBe(10.255);
    expect(ctx.value()['netWt']).toBe(10.005); // not 10.004999999999999
    expect(ctx.engine.sources()['netWt']).toBe('system');
  });

  it('refuses AI writes to locked fields and says why, while applying the rest', () => {
    const result = ctx.engine.setFields({ netWt: 99, id: 5, grossWt: 5, hacker: 1 }, 'ai');
    expect(result.ok).toBe(false);
    expect(result.rejected).toEqual([
      { field: 'netWt', reason: 'access' },
      { field: 'id', reason: 'autoKey' },
      { field: 'hacker', reason: 'unknownField' },
    ]);
    expect(ctx.value()['grossWt']).toBe(5);
    expect(ctx.engine.sources()['grossWt']).toBe('ai');
  });

  it('refuses every untrusted write in Detail mode', () => {
    const d = setup('Detail', { tagNo: 'T-1', grossWt: 1 });
    expect(d.engine.setField('grossWt', 2, 'user').rejected).toEqual([{ field: 'grossWt', reason: 'detailMode' }]);
    expect(d.value()['grossWt']).toBe(1);
  });

  it("a trusted 'lookup' write fills read-only and hidden fields in ONE write", () => {
    const result = ctx.engine.setFields({ partyId: 42, partyName: 'Acme Traders' }, 'lookup');
    expect(result).toMatchObject({ ok: true, rejected: [] });
    expect(ctx.value()).toMatchObject({ partyId: 42, partyName: 'Acme Traders' });
    expect(ctx.engine.sources()['partyName']).toBe('lookup');
    // The same patch from the keyboard is refused: those fields are not editable.
    expect(ctx.engine.setFields({ partyId: 1 }, 'user').rejected).toEqual([{ field: 'partyId', reason: 'access' }]);
  });

  it('an editor error (LOOKUP_NOT_FOUND) is a client error: blocks submit, wins over required, cleared by reset', () => {
    ctx.engine.setEditorError('partyName', { code: 'LOOKUP_NOT_FOUND', params: { text: 'zz' } });
    expect(ctx.engine.clientErrors().get('partyName')).toEqual({ code: 'LOOKUP_NOT_FOUND', params: { text: 'zz' } });
    expect(ctx.engine.submit()).toBe(false);
    ctx.engine.setEditorError('partyName', null);
    expect(ctx.engine.clientErrors().get('partyName')?.code).toBe('FIELD_REQUIRED');

    ctx.engine.setEditorError('partyName', { code: 'LOOKUP_NOT_FOUND' });
    ctx.engine.reset();
    expect(ctx.engine.clientErrors().get('partyName')?.code).toBe('FIELD_REQUIRED');
  });

  it('dirty compares with the value right after reset, in every mode', () => {
    expect(ctx.engine.dirty()).toBe(false); // Add with defaults is not dirty yet
    ctx.engine.setField('grossWt', 5);
    expect(ctx.engine.dirty()).toBe(true);
    ctx.engine.setField('grossWt', null);
    expect(ctx.engine.dirty()).toBe(false); // back to the start: clean again
    ctx.engine.setField('remarks', 'x');
    ctx.engine.reset();
    expect(ctx.engine.dirty()).toBe(false);
  });

  it('select values from AI/DOM strings are normalized to the real option code', () => {
    ctx.engine.setField('purity', 'AU750', 'ai');
    expect(ctx.value()['purity']).toBe('AU750');
    expect(ctx.engine.clientErrors().has('purity')).toBe(false);
  });

  it('hides client errors until touched or submitted', () => {
    expect(ctx.engine.clientErrors().has('grossWt')).toBe(true);
    expect(ctx.engine.errorFor('grossWt')).toBeNull();
    expect(ctx.engine.submit()).toBe(false);
    expect(ctx.engine.errorFor('grossWt')).toMatchObject({ kind: 'client', error: { code: 'FIELD_REQUIRED' } });
  });

  it('never validates hidden fields', () => {
    expect(ctx.engine.clientErrors().has('id')).toBe(false);
    expect(ctx.engine.clientErrors().has('partyId')).toBe(false);
  });

  it('maps INLINE server messages by serverName, clears on edit, resets on a new response', () => {
    const msg: FieldMessage = { code: 'WT_TOO_HIGH', displayType: 'INLINE', text: 'Too high', field: 'GROSS_WT' };
    ctx.messages.set([msg, { code: 'X', displayType: 'TOAST', text: 'ignored', field: 'stoneWt' }]);
    expect(ctx.engine.errorFor('grossWt')).toMatchObject({ kind: 'server' });
    expect(ctx.engine.serverErrors().has('stoneWt')).toBe(false); // only INLINE messages map to fields

    ctx.engine.setField('grossWt', 4);
    expect(ctx.engine.serverErrors().has('grossWt')).toBe(false);

    ctx.messages.set([{ ...msg }]); // a new save attempt returns the error again
    expect(ctx.engine.serverErrors().has('grossWt')).toBe(true);
  });

  describe('Copy', () => {
    const original = {
      id: 9, tagNo: 'T-100', partyId: 3, partyName: 'Acme', grossWt: 7, stoneWt: 1, netWt: 6,
      purity: 'AU916', remarks: 'rush order', updatedAt: '2026-12-14T19:49:51.470183+00:00', extra: 'not a field',
    };

    it('clears keys of both kinds and the row key, and drops the row version', () => {
      const c = setup('Copy', original);
      expect(c.value()).toMatchObject({ id: null, tagNo: null, partyId: 3, grossWt: 7, netWt: 6 });
      expect(c.value()).not.toHaveProperty('updatedAt'); // row version must not leak into a new record
      expect(c.value()).not.toHaveProperty('extra'); // only entity fields are copied
    });

    it('applies defaults.copy: keep (default), clear, or a fixed value', () => {
      const c = setup('Copy', original);
      expect(c.value()).toMatchObject({ partyName: 'Acme', remarks: null, purity: 'AU750' });
    });

    it('recalculates and does not share objects with the original', () => {
      const withArray: EntityDef = { ...entity, fields: [...entity.fields, { name: 'tags', label: 'TAGS', type: 'multiselect' }] };
      const tags = ['a'];
      const c = setup('Copy', { ...original, stoneWt: 2, tags }, { entity: signal(withArray) });
      expect(c.value()['netWt']).toBe(5);
      expect(c.value()['tags']).toEqual(['a']);
      expect(c.value()['tags']).not.toBe(tags);
    });
  });

  it('Edit mode tracks modified fields against initial (10 vs "10.000" is not a change)', () => {
    const e = setup('Edit', { id: 1, tagNo: 'T-1', grossWt: 10, stoneWt: 0, netWt: 10, purity: 'AU916' });
    e.engine.setField('grossWt', '10.000');
    expect(e.engine.modifiedFields().size).toBe(0);
    e.engine.setField('stoneWt', 1);
    expect([...e.engine.modifiedFields()].sort()).toEqual(['netWt', 'stoneWt']);
    expect(e.engine.stateOf('tagNo')?.reason).toBe('primaryKey');
  });

  it('the engine follows the screen-owned mode signal and never changes it', () => {
    expect(ctx.engine.stateOf('tagNo')?.editable).toBe(true);
    ctx.modeSig.set('Edit');
    expect(ctx.engine.stateOf('tagNo')?.reason).toBe('primaryKey');
    ctx.engine.reset();
    expect(ctx.modeSig()).toBe('Edit');
  });

  describe('Enter order', () => {
    it('follows the layout (section order, then field order), skipping locked fields', () => {
      expect(ctx.engine.focusOrder()).toEqual(['tagNo', 'stoneWt', 'grossWt', 'purity', 'remarks']);
      expect(ctx.engine.nextFocusField('grossWt')).toBe('purity');
      expect(ctx.engine.nextFocusField('remarks')).toBeNull();
      expect(ctx.engine.nextFocusField('purity', -1)).toBe('grossWt');
      expect(ctx.engine.nextFocusField(null)).toBe('tagNo');
    });

    it('falls back to entity field order without a layout', () => {
      const c = setup('Add', {}, { layout: undefined });
      expect(c.engine.focusOrder()).toEqual(['tagNo', 'grossWt', 'stoneWt', 'purity', 'remarks']);
    });
  });

  describe('onChange', () => {
    it('fires for every source, including AI, with the whole record', () => {
      const spy = vi.fn();
      ctx.engine.onChange('grossWt', spy);
      ctx.engine.setField('grossWt', 3, 'ai');
      expect(spy).toHaveBeenCalledWith({ field: 'grossWt', value: 3, values: expect.objectContaining({ grossWt: 3, netWt: 3 }), source: 'ai' });
    });

    it('fires for calculated targets with source "system"', () => {
      const spy = vi.fn();
      ctx.engine.onChange('netWt', spy);
      ctx.engine.setField('grossWt', 3);
      expect(spy).toHaveBeenCalledWith(expect.objectContaining({ field: 'netWt', value: 3, source: 'system' }));
    });

    it("'*' hears every field, written and calculated", () => {
      const spy = vi.fn();
      ctx.engine.onChange('*', spy);
      ctx.engine.setField('grossWt', 3);
      expect(spy.mock.calls.map(([c]) => c.field)).toEqual(['grossWt', 'netWt']);
    });

    it('does not fire for refused writes, and stops after unsubscribe', () => {
      const spy = vi.fn();
      const off = ctx.engine.onChange('netWt', spy);
      ctx.engine.setField('netWt', 1, 'ai');
      expect(spy).not.toHaveBeenCalled();
      off();
      ctx.engine.setField('grossWt', 3);
      expect(spy).not.toHaveBeenCalled();
    });

    it('a failing handler is logged and does not stop the others or undo the write', () => {
      const logError = vi.fn();
      const c = setup('Add', {}, { logError });
      const ok = vi.fn();
      c.engine.onChange('grossWt', () => { throw new Error('boom'); });
      c.engine.onChange('grossWt', ok);
      c.engine.setField('grossWt', 2);
      expect(ok).toHaveBeenCalled();
      expect(c.value()['grossWt']).toBe(2);
      expect(logError).toHaveBeenCalledWith(expect.any(Error), 'FormEngine.onChange(grossWt)');
    });
  });

  it('confirm() turns an AI value into a user value; other fields keep their marker', () => {
    ctx.engine.setFields({ grossWt: 5, stoneWt: 1 }, 'ai');
    ctx.engine.confirm('grossWt');
    expect(ctx.engine.sources()).toMatchObject({ grossWt: 'user', stoneWt: 'ai', netWt: 'system' });
    expect(ctx.value()['grossWt']).toBe(5);
  });

  it('runs named validators passed in by the screen', () => {
    const tagged: EntityDef = { ...entity, fields: entity.fields.map((f) => (f.name === 'tagNo' ? { ...f, validators: ['tagFormat'] } : f)) };
    const tagFormat = (v: unknown) => (/^T-\d+$/.test(String(v)) ? null : { code: 'TAG_FORMAT' });
    const c = setup('Add', {}, { entity: signal(tagged), validators: { tagFormat } });
    c.engine.setField('tagNo', 'X1');
    expect(c.engine.errorFor('tagNo')).toMatchObject({ kind: 'client', error: { code: 'TAG_FORMAT' } });
    c.engine.setField('tagNo', 'T-1');
    expect(c.engine.errorFor('tagNo')).toBeNull();
  });

  it('describe() gives an AI agent labels, values, locks and errors', () => {
    ctx.engine.submit();
    const d = ctx.engine.describe((code) => `T(${code})`);
    const net = d.fields.find((f) => f.field === 'netWt')!;
    expect(net).toMatchObject({ label: 'T(NET_WT)', type: 'number', editable: false, reason: 'access', formula: 'grossWt - stoneWt' });
    expect(d.fields.find((f) => f.field === 'grossWt')!.error).toBe('T(FIELD_REQUIRED)');
    expect(d.fields.find((f) => f.field === 'purity')!.options).toEqual([
      { code: 'AU916', label: 'T(22K)' },
      { code: 'AU750', label: 'T(18K)' },
    ]);
    expect(d.fields.some((f) => f.field === 'partyId')).toBe(false); // hidden fields are not exposed
  });

  it('exposes metadata errors and warnings instead of throwing', () => {
    const bad: EntityDef = { name: 'x', rowKey: 'x', fields: [{ name: 'x', label: 'X', type: 'number', formula: 'x + 1' }] };
    const e = new FormEngine({ entity: signal(bad), mode: signal<Mode>('Add'), value: signal({}), initial: signal({}) });
    expect(e.configError()?.message).toMatch(/Circular/);

    const warn: EntityDef = { name: 'y', rowKey: 'y', fields: [{ name: 'y', label: 'Y', type: 'text', validators: ['nope'] }] };
    const w = new FormEngine({ entity: signal(warn), mode: signal<Mode>('Add'), value: signal({}), initial: signal({}) });
    expect(w.configWarnings()).toEqual(['Unknown validator y: nope']);
  });
});
