import { describe, expect, it } from 'vitest';
import { lineAmount, lineGrams, stoneWeight } from './tag-weights';

/** The same cases as the server's TagWeightsTests: screen and server must never disagree. */
describe('tag weights (screen preview)', () => {
  it('converts carats to grams per line, rounded to 3 decimals', () => {
    expect(lineGrams(0.013, 'CT')).toBe(0.003); // 0.0026
    expect(lineGrams('0.012', 'CT')).toBe(0.002); // 0.0024
    expect(lineGrams(1, 'CT')).toBe(0.2);
    expect(lineGrams(1.234, 'G')).toBe(1.234);
    expect(lineGrams(null, 'CT')).toBeNull();
    expect(lineGrams(1, null)).toBeNull();
  });

  it('sums the rounded lines, not the grams of the summed carats', () => {
    const lines = [0.012, 0.012, 0.012].map((weight) => ({ weight, weightUnit: 'CT' }));
    expect(stoneWeight(lines)).toBe(0.006); // 0.036 ct converted at once would be 0.007
  });

  it('prices a line as money, half away from zero; no rate means a typed amount', () => {
    expect(lineAmount(0.013, 45000)).toBe(585);
    expect(lineAmount(0.005, 1)).toBe(0.01);
    expect(lineAmount(0.5, null)).toBeNull();
  });
});
