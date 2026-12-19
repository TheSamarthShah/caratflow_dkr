import { Decimal } from '@cf/ui/core';

/**
 * The tag screen's copy of the server's weight math (C# TagWeights). The server recomputes everything and
 * refuses a different value (WEIGHT_MISMATCH), so these exist only for the live preview, and must round at the
 * same places: a carat line → grams per line, stone weight = sum of the ROUNDED lines, net exact, fine once
 * (the fineWt field's formula + scale 3). Decimal, never plain JS numbers; half away from zero everywhere.
 */
const GRAMS_PER_CARAT = Decimal.from('0.2')!;

/** One stone line in grams: carats × 0.2 rounded to 3 decimals, grams as they are. Null while incomplete. */
export function lineGrams(weight: unknown, unit: unknown): number | null {
  const w = Decimal.from(weight);
  if (!w) return null;
  if (unit === 'CT') return w.times(GRAMS_PER_CARAT).round(3).toNumber();
  return unit === 'G' ? w.toNumber() : null;
}

/** A priced line's amount (money, 2 decimals). Null without a rate: then the amount is typed in. */
export function lineAmount(weight: unknown, rate: unknown): number | null {
  const w = Decimal.from(weight);
  const r = Decimal.from(rate);
  return w && r ? w.times(r).round(2).toNumber() : null;
}

/** The tag's stone weight: the sum of the lines' already rounded grams. */
export function stoneWeight(lines: readonly Readonly<Record<string, unknown>>[]): number {
  return lines
    .reduce((sum, line) => sum.plus(Decimal.from(lineGrams(line['weight'], line['weightUnit'])) ?? Decimal.ZERO), Decimal.ZERO)
    .toNumber();
}
