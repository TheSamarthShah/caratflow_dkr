import { Decimal, formatNumber } from '@cf/ui/core';

type Text = (code: string, params?: Record<string, unknown>) => string;

export const money = (value: unknown): string => formatNumber(value, 2);
/** Exact, from stored money or a typed amount; empty is 0. */
export const dec = (value: unknown): Decimal => Decimal.from(value) ?? Decimal.ZERO;

/** "Owes ₹60,000.00", "Credit ₹5,000.00" or "Nothing owed": a balance is never shown as a bare minus. */
export function balanceText(balance: Decimal, text: Text): string {
  const side = balance.compare(Decimal.ZERO);
  return side === 0 ? text('ACCOUNT_EVEN') : text(side > 0 ? 'ACCOUNT_OWES' : 'ACCOUNT_CREDIT', { amount: money(balance.abs().toNumber()) });
}

/** "Bill MAIN/2627/000123", "Opening balance". */
export const docText = (doc: { kind: string; docNo: string | null }, text: Text): string =>
  [text(`UDHAAR_KIND_${doc.kind}`), doc.docNo].filter(Boolean).join(' ');

/** Money to divide over debts, oldest first (they come in that order): exact, nothing rounded. Answers one amount per debt. */
export function divideOldestFirst(amount: Decimal, dues: readonly unknown[]): Decimal[] {
  let left = amount.compare(Decimal.ZERO) > 0 ? amount : Decimal.ZERO;
  return dues.map((value) => {
    const due = dec(value);
    const part = left.compare(due) < 0 ? left : due;
    left = left.minus(part);
    return part;
  });
}
