import { formatNumber } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { BillContent, BillTotals, LineInput, OldGoldInput, Row } from '../bill/bill-model';
import type { InvoicePrint, LineSums, TaxSummaryRow } from '../bill-print/print-model';

/** Estimates (D19), as the API takes and answers them (C# EstimateModels). No paid amount anywhere, on purpose. */
export type EstimateTotals = Omit<BillTotals, 'paidTotal' | 'taxRuleVersion'>;
export type EstimateStatus = 'OPEN' | 'PART_SOLD' | 'SOLD' | 'EXPIRED';

export interface EstimateRequest {
  partyId: number | null;
  custName: string | null;
  custPhone: string | null;
  custAddress: string | null;
  custStateCode: string | null;
  lines: LineInput[];
  oldGold: OldGoldInput[];
  /** The held bill on the screen, if any. It stays as it was last held. */
  sourceInvoiceId: number | null;
  /** One estimate per key, so a repeated save is safe. */
  saveKey: string;
  /** The totals the customer was shown: with any other price the server saves nothing. */
  shown: EstimateTotals;
}

/** A bill made from the estimate; `invoiceNo` is null while it is held. */
export interface EstimateBill { id: number; status: 'DRAFT' | 'POSTED' | 'VOID'; invoiceNo: string | null; invoiceDate: string; oldGoldTotal: number }

export interface EstimateDto {
  id: number;
  estimateNo: string;
  estimateDate: string;
  validUntil: string;
  status: EstimateStatus;
  pieces: number;
  piecesSold: number;
  seller: { name: string; legalName: string | null; address: string; phone: string | null };
  partyId: number | null;
  custName: string | null;
  custPhone: string | null;
  custAddress: string | null;
  custStateCode: string;
  totals: EstimateTotals;
  lines: Row[];
  oldGold: Row[];
  createdAt: string;
  createdBy: string;
  /** Set when a bill with this total would need a PAN the customer has not given: the legal limit. */
  panNeededAbove: number | null;
  bills: EstimateBill[];
}

export interface EstimatePrint { estimate: EstimateDto; taxSummary: TaxSummaryRow[]; sums: LineSums }

/** What a new bill starts from (C# EstimateForBill). */
export interface EstimateForBill {
  id: number;
  estimateNo: string;
  estimateDate: string;
  validUntil: string;
  expired: boolean;
  oldNet: number;
  partyId: number | null;
  partyInactive: boolean;
  custName: string | null;
  custPhone: string | null;
  custAddress: string | null;
  custStateCode: string | null;
  custGstin: string | null;
  lines: { tagId: number; tagNo: string; tagRowVersion: number; discountAmount: number }[];
  leftOut: { tagNo: string; reason: 'SOLD' | 'REMOVED' | 'SENT_BACK' | 'OTHER_BRANCH'; invoiceNo: string | null }[];
  changed: { tagNo: string; changes: ('WEIGHT' | 'PURITY' | 'MAKING' | 'STONES')[] }[];
  oldGold: Row[];
  oldGoldTakenOn: string | null;
  bills: EstimateBill[];
}

/** Everything on the counter except the payments, which an estimate never takes. */
export function estimateRequest(content: BillContent, billId: number | null, saveKey: string, shown: BillTotals): EstimateRequest {
  const { partyId, custName, custPhone, custAddress, custStateCode, lines, oldGold } = content;
  const { isInterState, taxableTotal, cgstTotal, sgstTotal, igstTotal, invoiceTotal, oldGoldTotal, roundOff, netPayable } = shown;
  return {
    partyId, custName, custPhone, custAddress, custStateCode, lines, oldGold, sourceInvoiceId: billId, saveKey,
    shown: { isInterState, taxableTotal, cgstTotal, sgstTotal, igstTotal, invoiceTotal, oldGoldTotal, roundOff, netPayable },
  };
}

type Text = (code: string, params?: Record<string, unknown>) => string;

/** The counter's banner over a bill made from an estimate. `now`: today's total, null while it is being priced. */
export function fromEstimateTexts(from: EstimateForBill, now: number | null, text: Text) {
  const money = (v: number) => formatNumber(v, 2);
  const posted = from.bills.filter((b) => b.status === 'POSTED').map((b) => b.invoiceNo).join(', ');
  const held = from.bills.filter((b) => b.status === 'DRAFT').length;
  // Something the customer was offered is missing, or may be sold a second time: red. The rest is good to know.
  const stop = [
    ...from.leftOut.map((p) => text(
      p.reason === 'SOLD' && !p.invoiceNo ? 'ESTIMATE_LEFT_OUT_SOLD_ELSEWHERE' : `ESTIMATE_LEFT_OUT_${p.reason}`, { tagNo: p.tagNo, no: p.invoiceNo })),
    ...(from.oldGoldTakenOn ? [text('ESTIMATE_GOLD_TAKEN', { no: from.oldGoldTakenOn })] : []),
    ...(posted ? [text('ESTIMATE_ALREADY_BILLED', { no: posted })] : []),
    ...(held ? [text('ESTIMATE_ALREADY_HELD', { n: held })] : []),
  ];
  const check = [
    ...stop,
    ...from.changed.map((p) => text('ESTIMATE_PIECE_CHANGED', {
      tagNo: p.tagNo, what: p.changes.map((c) => text(`ESTIMATE_CHANGE_${c}`)).join(', '),
    })),
    ...(from.expired ? [text('ESTIMATE_EXPIRED_ON', { date: formatDateOnly(from.validUntil) })] : []),
    ...(from.partyInactive ? [text('ESTIMATE_PARTY_INACTIVE')] : []),
  ];
  return {
    kind: stop.length ? 'error' as const : 'info' as const,
    heading: text('ESTIMATE_BILL_FROM', { no: from.estimateNo, date: formatDateOnly(from.estimateDate) }),
    totals: now === null ? text('ESTIMATE_OLD_TOTAL', { old: money(from.oldNet) }) : text('ESTIMATE_OLD_NEW_TOTAL', { old: money(from.oldNet), now: money(now) }),
    check,
  };
}

/**
 * The estimate in the shape the bill's print page takes. Only what an estimate has: no invoice number, payment, PAN, GSTIN
 * or BIS number is there to print by mistake.
 */
export function estimateAsPrint({ estimate: e, taxSummary, sums }: EstimatePrint): InvoicePrint {
  return {
    copyNo: 1, taxSummary, sums,
    estimate: { no: e.estimateNo, validUntil: e.validUntil },
    bill: {
      id: null, rowVersion: null, status: 'DRAFT', invoiceNo: null, invoiceDate: e.estimateDate,
      partyId: e.partyId, custName: e.custName, custPhone: e.custPhone, custAddress: e.custAddress, custStateCode: e.custStateCode, custGstin: null,
      totals: { ...e.totals, taxRuleVersion: '', paidTotal: 0 },
      lines: e.lines, oldGold: e.oldGold, payments: [], rateNotToday: false,
      seller: { ...e.seller, stateCode: null, gstin: null, bisNo: null },
    },
  };
}
