import { describe, expect, it } from 'vitest';
import { Decimal, formatNumber, parseNumberInput, roundTo } from './decimal';

const d = (v: unknown) => Decimal.from(v)!;

describe('Decimal', () => {
  it('adds exactly where floats drift', () => {
    expect(0.1 + 0.2).not.toBe(0.3); // the bug we are avoiding
    expect(d(0.1).plus(d(0.2)).toNumber()).toBe(0.3);
  });

  it('rounds half away from zero like PostgreSQL ROUND(numeric)', () => {
    expect((1.005).toFixed(2)).toBe('1.00'); // native JS gets this wrong
    expect(d('1.005').round(2).toString()).toBe('1.01');
    expect(d('2.5').round(0).toString()).toBe('3');
    expect(d('-2.5').round(0).toString()).toBe('-3');
    expect(roundTo(9.1625, 3)).toBe(9.163);
  });

  it('computes fine gold exactly: 10.005 g of 22K (91.6%)', () => {
    const fine = d('10.005').times(d('91.6')).div(d(100))!;
    expect(fine.toString()).toBe('9.16458');
    expect(fine.round(3).toString(3)).toBe('9.165');
  });

  it('parses exponent and edge forms', () => {
    expect(d('1e-3').toString()).toBe('0.001');
    expect(d('.5').toString()).toBe('0.5');
    expect(d('-0').toString()).toBe('0');
    expect(Decimal.from('abc')).toBeNull();
    expect(Decimal.from('')).toBeNull();
    expect(Decimal.from(Number.NaN)).toBeNull();
  });

  it('returns null on division by zero', () => {
    expect(d(5).div(Decimal.ZERO)).toBeNull();
  });

  it('reports fraction and integer digits for NUMERIC(p,s) checks', () => {
    expect(d('12.340').fractionDigits()).toBe(2);
    expect(d('0.5').integerDigits()).toBe(0);
    expect(d('-123.4').integerDigits()).toBe(3);
    expect(d('5').toString(3)).toBe('5.000');
  });
});

describe('parseNumberInput', () => {
  it('accepts Indian grouping, spaces, unicode minus and a trailing dot', () => {
    expect(parseNumberInput('1,23,456.78')).toEqual({ ok: true, value: 123456.78 });
    expect(parseNumberInput(' 12. ')).toEqual({ ok: true, value: 12 });
    expect(parseNumberInput('−5.5')).toEqual({ ok: true, value: -5.5 });
    expect(parseNumberInput('')).toEqual({ ok: true, value: null });
  });

  it('rejects junk and exponent notation', () => {
    expect(parseNumberInput('12a').ok).toBe(false);
    expect(parseNumberInput('1e5').ok).toBe(false);
  });
});

describe('formatNumber', () => {
  it('uses lakh/crore grouping and fixed scale', () => {
    expect(formatNumber(1234567.8, 2)).toBe('12,34,567.80');
    expect(formatNumber(1.005, 2)).toBe('1.01');
    expect(formatNumber(null, 2)).toBe('');
  });
});
