import { Decimal } from '@cf/ui/core';
import { BillOnAccount, InvoiceDto } from '../bill/bill-model';

/**
 * What `POST api/sales/invoices/{id}/print` answers (C# InvoicePrint.cs). Everything the page prints is in here, as the
 * bill stored it at POST; the page adds no maths and reads no branch, party or category of today.
 */
export interface InvoicePrint {
  /** 1 = original for the recipient; 2 and up = reprints. */
  copyNo: number;
  bill: InvoiceDto;
  taxSummary: TaxSummaryRow[];
  sums: LineSums;
  /** A POSTED bill with a rest on udhaar (D24): how it stands on the day of this copy. */
  onAccount?: BillOnAccount | null;
  /**
   * Set = the page is an ESTIMATE (D19), not a bill: the same sheet with the band "ESTIMATE - NOT A BILL" and without
   * everything that would make it look like a tax invoice. Made by estimateAsPrint().
   */
  estimate?: { no: string; validUntil: string };
}

export interface TaxSummaryRow {
  hsnCode: string;
  cgstPercent: number;
  sgstPercent: number;
  igstPercent: number;
  taxableValue: number;
  cgstAmount: number;
  sgstAmount: number;
  igstAmount: number;
}

export interface LineSums {
  pieces: number;
  grossWt: number;
  stoneWt: number;
  netWt: number;
  metalValue: number;
  makingAmount: number;
  stoneAmount: number;
  discountAmount: number;
  taxableValue: number;
}

export type PaperSize = 'A4' | 'A5';

/**
 * The GST rules are not confirmed by a CA yet: while the version that priced the bill says "assumed", the page is a
 * sample. Fail safe: a missing or empty version is a sample too. No setting turns this off.
 */
export function isSample(taxRuleVersion: string | null | undefined): boolean {
  return !taxRuleVersion?.trim() || taxRuleVersion.toLowerCase().includes('assumed');
}

/**
 * A money amount from JSON as its exact text with two decimals. JSON turns 1234.50 into the number 1234.5, whose
 * shortest form is "1234.5": read as text without care, that is five paise instead of fifty. Decimal.from reads the
 * number's shortest round-trip text (no binary maths), and toString(2) pads it to "1234.50". Only called on stored
 * money (NUMERIC(14,2)): more than two decimals, a negative or a non-number is a bug and throws, never rounds.
 */
export function moneyText(value: number): string {
  const decimal = Decimal.from(value);
  if (!decimal || decimal.compare(Decimal.ZERO) < 0 || decimal.fractionDigits() > 2) {
    throw new Error(`Not a stored money amount: ${String(value)}`);
  }
  return decimal.toString(2);
}
