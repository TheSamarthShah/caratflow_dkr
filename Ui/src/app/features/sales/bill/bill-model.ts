import { cellKey, FieldMessage, RowKey } from '@cf/ui/core';
import { ApiMessage } from '../../../core/models/api.model';

/**
 * The billing counter's data, apart from the screen: what the API takes and returns (C# InvoiceModels), which rows
 * may be priced, and which row a server message belongs to. Pure functions; no maths on money or weights here.
 */
export type Row = Record<string, unknown>;

export interface LineInput { tagId: number; tagRowVersion: number; discountAmount: number }
export interface OldGoldInput {
  description: string | null;
  metalType: string | null;
  grossWt: number | null;
  lessWt: number;
  touchPercent: number | null;
}
export interface PaymentInput { mode: string | null; amount: number | null; reference: string | null }

/** Everything the cashier enters. A party's own details are not sent: the server reads them. */
export interface BillContent {
  partyId: number | null;
  custName: string | null;
  custPhone: string | null;
  custAddress: string | null;
  custStateCode: string | null;
  lines: LineInput[];
  oldGold: OldGoldInput[];
  payments: PaymentInput[];
  /** What is not paid now goes on the customer's account (D24). Only with a party. */
  restOnUdhaar: boolean;
}
/**
 * `saveKey`: a new bill's key (save only, while `id` is null): the server holds one bill per key, so a repeat is safe.
 * `estimateId`: the estimate a new bill was made from (D19). Set by the first save only; it never changes after that.
 */
export type InvoiceRequest = BillContent & { id: number | null; rowVersion: number | null; saveKey?: string | null; estimateId?: number | null };

export interface BillTotals {
  isInterState: boolean;
  taxRuleVersion: string;
  taxableTotal: number;
  cgstTotal: number;
  sgstTotal: number;
  igstTotal: number;
  invoiceTotal: number;
  oldGoldTotal: number;
  roundOff: number;
  netPayable: number;
  paidTotal: number;
}

export interface InvoiceDto {
  id: number | null;
  rowVersion: number | null;
  status: 'DRAFT' | 'POSTED' | 'VOID';
  invoiceNo: string | null;
  invoiceDate: string;
  partyId: number | null;
  custName: string | null;
  custPhone: string | null;
  custAddress: string | null;
  custStateCode: string;
  custGstin: string | null;
  totals: BillTotals;
  lines: Row[];
  oldGold: Row[];
  payments: Row[];
  rateNotToday: boolean;
  /** Who sold it, from the bill's own snapshot at POST. Null on a draft and on bills posted before migration 113. */
  seller?: InvoiceSeller | null;
  /** When it was posted and by whom (null on a draft). */
  postedAt?: string | null;
  postedBy?: string | null;
  /** The estimate this bill was made from (D19); null for every other bill. */
  estimateId?: number | null;
  estimateNo?: string | null;
  /** D24: the rest (net payable - paid) is, or will be, on the customer's account. */
  restOnUdhaar?: boolean;
  /** A VOID bill's void: who, when, why, the refunds. Null on every other bill. */
  void?: InvoiceVoid | null;
}

/** C# InvoiceVoid. `oldGoldReturned`: null when the bill took no old gold. */
export interface InvoiceVoid {
  reason: string;
  voidedAt: string;
  voidedBy: string;
  oldGoldReturned: boolean | null;
  refunds: InvoiceRefund[];
}

/** One refund of a void. `refundedOn`: the Indian calendar day the money went back ('YYYY-MM-DD'). */
export interface InvoiceRefund {
  mode: string;
  amount: number;
  reference: string | null;
  refundedOn: string;
}

/**
 * C# BillOnAccount: a bill with a rest on udhaar as it stands today (D24), for its print and for the void panel.
 * `balanceAfterVoid` below 0: money received for this bill stays as the customer's credit.
 */
export interface BillOnAccount { rest: number; received: number; due: number; balance: number; balanceAfterVoid: number; asOf: string }

/** What a void sends: the bill's version, why, the money handed back, and the old-gold answer. */
export interface VoidRequest {
  rowVersion: number;
  reason: string;
  refunds: { mode: string; amount: number; reference: string | null }[];
  oldGoldReturned: boolean;
}

/** C# InvoiceSeller. `address`: address, then "city - PIN" on a second line. */
export interface InvoiceSeller {
  name: string | null;
  legalName: string | null;
  address: string | null;
  phone: string | null;
  stateCode: string | null;
  gstin: string | null;
  bisNo: string | null;
}
/** `alreadySaved` (save only): the key was already used; `bill` is that bill AS STORED, maybe POSTED or with other content. */
export interface InvoiceResponse { bill: InvoiceDto; stateAssumed: boolean; warnings: ApiMessage[]; alreadySaved?: boolean }

export interface DraftListItem extends Row {
  id: number;
  rowVersion: number;
  custName: string | null;
  items: number;
  netPayable: number;
  updatedAt: string;
}

/** What the counter needs of a TagDto. */
export interface ScannedTag { id: number; tagNo: string; status: 'IN_STOCK' | 'SOLD' | 'REMOVED' | 'SENT_BACK'; rowVersion: number }

/** Row keys in request order: message `lines[2].x` belongs to `lines[2]` here, whatever was added or removed since. */
export interface RowIndex { lines: RowKey[]; oldGold: RowKey[]; payments: RowKey[] }
export interface PriceInput { body: InvoiceRequest; index: RowIndex }

const text = (v: unknown): string | null => (typeof v === 'string' ? v.trim() || null : null);
/** A typed number that parsed; text that is not a number stays text in the grid and counts as missing here. */
export const num = (v: unknown): number | null => (typeof v === 'number' && Number.isFinite(v) ? v : null);

export function billContent(
  header: Row, lines: readonly Row[], oldGold: readonly Row[], payments: readonly Row[], restOnUdhaar = false,
): BillContent {
  const partyId = num(header['partyId']);
  const own = (field: string) => (partyId === null ? text(header[field]) : null);
  return {
    partyId,
    custName: own('custName'),
    custPhone: own('custPhone'),
    custAddress: own('custAddress'),
    custStateCode: own('custStateCode'),
    lines: lines.map((l) => ({
      tagId: l['tagId'] as number, tagRowVersion: l['tagRowVersion'] as number, discountAmount: num(l['discountAmount']) ?? 0,
    })),
    oldGold: oldGold.map((o) => ({
      description: text(o['description']), metalType: text(o['metalType']), grossWt: num(o['grossWt']),
      lessWt: num(o['lessWt']) ?? 0, touchPercent: num(o['touchPercent']),
    })),
    payments: payments.map((p) => ({ mode: text(p['mode']), amount: num(p['amount']), reference: text(p['reference']) })),
    restOnUdhaar: restOnUdhaar && partyId !== null, // a walk-in never owes
  };
}

export const contentOf = (bill: InvoiceDto) => billContent({ ...bill }, bill.lines, bill.oldGold, bill.payments, bill.restOnUdhaar ?? false);

/** Text in a number cell ("12x"): nothing may be priced until it is corrected. Empty is fine. */
const notANumber = (v: unknown) => v !== null && v !== undefined && v !== '' && num(v) === null;

/**
 * What to price. A half-typed payment or old gold row is left out, so the rest of the bill still gets its total.
 * Complete HERE means: payment = mode + amount; old gold = metal, gross and touch. The reference and the description
 * are not needed (nor sent) for a price, only for Hold and Post; otherwise "still due" would be wrong while the
 * cashier types a UPI reference.
 * Null = nothing to price (an empty bill) or a value that is not a number.
 */
export function priceInput(content: BillContent, keys: RowIndex, lines: readonly Row[], oldGold: readonly Row[]): PriceInput | null {
  if (!content.lines.length && !content.oldGold.length) return null;
  if (lines.some((l) => notANumber(l['discountAmount'])) || oldGold.some((o) => notANumber(o['lessWt']))) return null;
  const gold = content.oldGold.map((row, i) => ({ row, key: keys.oldGold[i] }))
    .filter(({ row }) => row.metalType !== null && row.grossWt !== null && row.touchPercent !== null);
  const paid = content.payments.map((row, i) => ({ row, key: keys.payments[i] }))
    .filter(({ row }) => row.mode !== null && row.amount !== null);
  return {
    body: {
      ...content, id: null, rowVersion: null,
      oldGold: gold.map(({ row }) => ({ ...row, description: null })),
      payments: paid.map(({ row }) => ({ ...row, reference: null })),
    },
    index: { lines: keys.lines, oldGold: gold.map((g) => g.key), payments: paid.map((p) => p.key) },
  };
}

// ---- comparing two bills -----------------------------------------------------------------------------------------

const same = (a: Row, b: Row, ignore: readonly string[]) => {
  const fields = new Set([...Object.keys(a), ...Object.keys(b)]);
  return [...fields].every((f) => ignore.includes(f) || (a[f] ?? null) === (b[f] ?? null));
};
const sameRows = (a: readonly Row[], b: readonly Row[], ignore: readonly string[]) =>
  a.length === b.length && a.every((row, i) => same(row, b[i], ignore));

/**
 * Every weight, rate, percentage, amount and total of both bills. Not just net payable: round-off can hide a changed
 * line, and CGST + SGST can turn into IGST at the same total.
 * KEEP IN STEP with the server's check when it posts (InvoicePostService.SamePrice): both ignore exactly the same
 * fields, else a bill passes one check and fails the other. Ignored: the rules version's name; per line the rate and
 * tax rule ids, HSN, tag number, purity code, "rate not today" and the names shown (category, purity, HUIDs: a renamed
 * category is not a new price); per old gold row the rate id, "rate not today" and the description. The rest on udhaar
 * (D24) needs no line here: it is net payable - paid, and both are totals.
 */
export function samePrice(shown: InvoiceDto, now: InvoiceDto): boolean {
  return same({ ...shown.totals }, { ...now.totals }, ['taxRuleVersion'])
    && sameRows(shown.lines, now.lines,
      ['dailyRateId', 'taxRuleId', 'hsnCode', 'tagNo', 'purityCode', 'rateNotToday', 'itemName', 'purityName', 'huids'])
    && sameRows(shown.oldGold, now.oldGold, ['dailyRateId', 'rateNotToday', 'description']);
}

/** Is the stored bill the one we sent? The server cleans the phone, and fills in the branch's state when none was given. */
export function isWhatWeSent(sent: BillContent, stored: BillContent): boolean {
  const plain = (c: BillContent) => JSON.stringify({
    ...c, custPhone: c.custPhone?.replace(/[^\d+]/g, '') ?? null, custStateCode: sent.custStateCode === null ? null : c.custStateCode,
  });
  return plain(sent) === plain(stored);
}

// ---- server messages ---------------------------------------------------------------------------------------------

export interface RoutedBillMessages {
  customer: FieldMessage[];
  lines: Map<string, FieldMessage>;
  oldGold: Map<string, FieldMessage>;
  payments: Map<string, FieldMessage>;
  /** Everything without a field on this screen. */
  screen: ApiMessage[];
  /** Lines whose tag changed since the scan / is no longer for sale. */
  changed: RowKey[];
  unavailable: RowKey[];
}

const CUSTOMER_FIELDS = ['partyId', 'custName', 'custPhone', 'custAddress', 'custStateCode'];
/** Errors about the tag itself belong to its number, the first cell of the line. */
const LINE_FIELD: Record<string, string> = { tagId: 'tagNo', tagRowVersion: 'tagNo' };

/**
 * `lines[2].discountAmount` → the cell of the row that was third when the request was sent.
 * Posting names a bad tag only by number (no field), so `lineOf` finds its line.
 */
export function routeBillMessages(
  messages: readonly ApiMessage[], index: RowIndex, lineOf: (tagNoOrId: string) => RowKey | undefined,
): RoutedBillMessages {
  const out: RoutedBillMessages = {
    customer: [], lines: new Map(), oldGold: new Map(), payments: new Map(), screen: [], changed: [], unavailable: [],
  };
  for (const m of messages) {
    // The field decides where a message goes, not its display type: this screen shows TOAST and DIALOG texts too.
    const inline = (field: string): FieldMessage => ({ code: m.code, text: m.text, displayType: 'INLINE', field });
    const path = /^(lines|oldGold|payments)\[(\d+)\]\.(\w+)$/.exec(m.field ?? '');
    let part = path?.[1] as keyof RowIndex | undefined;
    let key = part && index[part][Number(path![2])];
    let field = path?.[3] ?? '';
    if (!m.field && m.code.startsWith('TAG_') && m.params?.['tagNo'] !== undefined) {
      part = 'lines';
      key = lineOf(String(m.params['tagNo']));
      field = 'tagId';
    }
    if (part && key !== undefined) {
      const cell = cellKey(key, part === 'lines' ? (LINE_FIELD[field] ?? field) : field);
      if (!out[part].has(cell)) out[part].set(cell, inline(cell));
      if (m.code === 'TAG_CHANGED_SINCE_SCAN') out.changed.push(key);
      if (m.code === 'TAG_NOT_AVAILABLE') out.unavailable.push(key);
    } else if (m.field && CUSTOMER_FIELDS.includes(m.field)) {
      out.customer.push(inline(m.field));
    } else {
      out.screen.push(m);
    }
  }
  return out;
}
