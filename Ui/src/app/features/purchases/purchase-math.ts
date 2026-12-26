import { Decimal } from '@cf/ui/core';

const PERCENT = Decimal.from('0.01')!;

/**
 * What a line's rate makes, rounded where the server rounds (C# PurchaseService, CHECK in migration 132): the charged fine weight to
 * 3 decimals, the metal's amount to 2, then stones and making on top. Null while something is missing.
 */
export function chargedFine(row: Readonly<Record<string, unknown>>): Decimal | null {
  const [gross, stone, charged] = [Decimal.from(row['grossWt']), Decimal.from(row['stoneWt']) ?? Decimal.ZERO, Decimal.from(row['chargedPercent']) ?? Decimal.from(row['touchPercent'])];
  return gross && charged ? gross.minus(stone).times(charged).times(PERCENT).round(3) : null;
}

export function amountOf(row: Readonly<Record<string, unknown>>): number | null {
  const [fine, rate] = [chargedFine(row), Decimal.from(row['ratePerGram'])];
  return fine && rate ? fine.times(rate).round(2).plus(Decimal.from(row['extraAmount']) ?? Decimal.ZERO).toNumber() : null;
}

/** What the shop's own GST rule makes of this bill, for a warning. */
export const gstOf = (goods: unknown, other: unknown, percent: number | null): Decimal | null =>
  percent === null ? null : (Decimal.from(goods) ?? Decimal.ZERO).plus(Decimal.from(other) ?? Decimal.ZERO).times(Decimal.from(percent)!).times(PERCENT).round(2);
