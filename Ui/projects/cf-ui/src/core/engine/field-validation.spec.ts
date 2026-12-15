import { describe, expect, it, vi } from 'vitest';
import { FieldDef } from '../models/field';
import { unknownValidators, validateValue, ValidationCodes } from './field-validation';
import { normalizeInput, storageOf } from './normalize';

const field = (extra: Partial<FieldDef> = {}): FieldDef => ({ name: 'f', label: 'F', type: 'text', ...extra });

describe('validateValue', () => {
  const amount = field({ type: 'number', precision: 10, scale: 3, min: 0 });

  it('never silently rounds user input: too many decimals is an error', () => {
    expect(validateValue(amount, 10.1234, false)).toEqual({ code: ValidationCodes.scaleExceeded, params: { scale: 3 } });
    expect(validateValue(amount, 10.123, false)).toBeNull();
  });

  it('checks NUMERIC(p,s) integer digits, min, max and non-numbers', () => {
    expect(validateValue(amount, 12345678, false)?.code).toBe(ValidationCodes.precisionExceeded);
    expect(validateValue(amount, -1, false)?.code).toBe(ValidationCodes.minValue);
    expect(validateValue(field({ type: 'number', max: 100 }), 100.001, false)?.code).toBe(ValidationCodes.maxValue);
    expect(validateValue(amount, '12abc', false)?.code).toBe(ValidationCodes.invalidNumber);
  });

  it('min/max compare as exact decimals (12 places): float noise is not an error, a real excess is', () => {
    const max = field({ type: 'number', max: 0.3 });
    expect(validateValue(max, 0.1 + 0.2, false)).toBeNull(); // 0.30000000000000004 is float noise for 0.3
    expect(validateValue(max, '0.300000000001', false)?.code).toBe(ValidationCodes.maxValue);
  });

  it('checks maxLength on text', () => {
    expect(validateValue(field({ maxLength: 3 }), 'abcd', false)).toEqual({ code: ValidationCodes.maxLength, params: { max: 3 } });
  });

  it('validates real calendar dates, timestamps with offset, and times', () => {
    expect(validateValue(field({ type: 'date' }), '2026-02-29', false)?.code).toBe(ValidationCodes.invalidDate); // not a leap year
    expect(validateValue(field({ type: 'date' }), '2028-02-29', false)).toBeNull();
    expect(validateValue(field({ type: 'datetime' }), '2026-12-15T10:00:00', false)?.code).toBe(ValidationCodes.invalidDateTime); // no offset
    expect(validateValue(field({ type: 'time' }), '23:59', false)).toBeNull();
    expect(validateValue(field({ type: 'time' }), '24:00', false)?.code).toBe(ValidationCodes.invalidTime);
  });

  it('treats empty and an unchecked required checkbox as missing', () => {
    expect(validateValue(field(), '  ', true)?.code).toBe(ValidationCodes.required);
    expect(validateValue(field({ type: 'checkbox' }), false, true)?.code).toBe(ValidationCodes.required);
    expect(validateValue(field({ type: 'checkbox' }), false, false)).toBeNull();
  });

  it('checks option codes against static options; async sources do not block', () => {
    const sel = field({ type: 'select', options: [{ code: 1, label: 'A' }] });
    expect(validateValue(sel, '1', false)).toBeNull();
    expect(validateValue(sel, 2, false)?.code).toBe(ValidationCodes.invalidOption);
    const multi = field({ type: 'multiselect', options: [{ code: 'A', label: 'A' }, { code: 'B', label: 'B' }] });
    expect(validateValue(multi, ['A', 'B'], false)).toBeNull();
    expect(validateValue(multi, ['A', 'Z'], false)?.code).toBe(ValidationCodes.invalidOption);
    expect(validateValue(field({ type: 'select', options: { source: 'branches' } }), 'ANY', false)).toBeNull();
  });

  describe('custom types use their declared storage', () => {
    const weight = field({ type: 'weight', storage: 'number', scale: 3 });

    it('a "weight" field gets the number rules', () => {
      expect(storageOf(weight)).toBe('number');
      expect(validateValue(weight, 1.2345, false)?.code).toBe(ValidationCodes.scaleExceeded);
      expect(normalizeInput(weight, '1,234.5')).toBe(1234.5);
    });

    it('an undeclared custom type is treated as text', () => {
      expect(storageOf(field({ type: 'huid' }))).toBe('text');
      expect(normalizeInput(field({ type: 'huid' }), 42)).toBe('42');
    });
  });

  describe('named validators', () => {
    const gstin = vi.fn((v: unknown) => (String(v).length === 15 ? null : { code: 'GSTIN_INVALID' }));
    const def = field({ validators: ['gstin'], maxLength: 15 });

    it('run after the built-in rules, with their own codes', () => {
      expect(validateValue(def, 'SHORT', false, { gstin })).toEqual({ code: 'GSTIN_INVALID' });
      expect(validateValue(def, '27ABCDE1234F1Z5', false, { gstin })).toBeNull();
      expect(validateValue(def, '27ABCDE1234F1Z5X', false, { gstin })?.code).toBe(ValidationCodes.maxLength);
    });

    it('do not run on empty values (that is "required"\'s job)', () => {
      gstin.mockClear();
      expect(validateValue(def, '', false, { gstin })).toBeNull();
      expect(gstin).not.toHaveBeenCalled();
    });

    it('unknown names are skipped and reported for config warnings', () => {
      expect(validateValue(def, 'SHORT', false, {})).toBeNull();
      expect(unknownValidators([def], {})).toEqual(['f: gstin']);
    });
  });
});

describe('normalizeInput (unchanged behaviour, keyed by storage)', () => {
  it('numbers: Indian grouping and stray commas', () => {
    expect(normalizeInput(field({ type: 'number' }), '1,23,456.780')).toBe(123456.78);
    expect(normalizeInput(field({ type: 'number' }), '12abc')).toBe('12abc'); // kept so validation can flag it
  });

  it('dates use local parts, never toISOString', () => {
    expect(normalizeInput(field({ type: 'date' }), new Date(2026, 11, 16, 0, 30))).toBe('2026-12-16');
    expect(normalizeInput(field({ type: 'date' }), '  ')).toBeNull();
  });

  it('option codes from strings, booleans, arrays', () => {
    expect(normalizeInput(field({ type: 'radio', options: [{ code: 1, label: 'One' }] }), '1')).toBe(1);
    expect(normalizeInput(field({ type: 'checkbox' }), 'true')).toBe(true);
    expect(normalizeInput(field({ type: 'multiselect' }), 'A')).toEqual(['A']);
    expect(normalizeInput(field({ type: 'multiselect' }), null)).toEqual([]);
  });
});
