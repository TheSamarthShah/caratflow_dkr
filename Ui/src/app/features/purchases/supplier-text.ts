import { Decimal } from '@cf/ui/core';
import { dec, money } from '../udhaar/udhaar-text';

type Text = (code: string, params?: Record<string, unknown>) => string;

/** "The shop owes ₹60,000.00", "The shop has paid ₹5,000.00 ahead" or "Nothing is owed": never a bare minus. */
export function supplierBalance(balance: unknown, text: Text): string {
  const value = dec(balance);
  const side = value.compare(Decimal.ZERO);
  return side === 0 ? text('SUPPLIER_EVEN') : text(side > 0 ? 'SUPPLIER_WE_OWE' : 'SUPPLIER_PAID_AHEAD', { amount: money(value.abs().toNumber()) });
}

/** "MAIN/P2627/000004", "Opening balance", or "Money back MAIN/…": what a taken back return left owing again. */
export const debtText = (debt: { kind: string; docNo: string | null }, text: Text): string => (
  debt.kind === 'OPENING' ? text('SUPPLIER_KIND_OPENING') : debt.kind === 'MONEY_BACK' ? text('SUPPLIER_KIND_MONEY_BACK', { no: debt.docNo }) : debt.docNo ?? '');
