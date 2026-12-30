import { HttpClient, HttpContext } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { firstValueFrom, Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { HANDLES_OWN_MESSAGES } from '../../core/interceptors/handles-own-messages';
import { ApiResponse } from '../../core/models/api.model';

export type CashKind = 'OPENING' | 'ADDED' | 'BANK' | 'EXPENSE' | 'OWNER' | 'OTHER';
export type CashDirection = 'IN' | 'OUT';

/** C# CashMovementDto. */
export interface CashEntry {
  id: number;
  businessDay: string;
  direction: CashDirection;
  kind: CashKind;
  amount: number;
  note: string | null;
  correctsId: number | null;
  correctedById: number | null;
  closingId: number | null;
  createdAt: string;
  createdBy: string;
  /** Made after the first count of its day, before the closing (D21: shown, never refused). */
  afterFirstCount: boolean;
  /** Made after its day was closed: counted by the next closing. */
  afterClosing: boolean;
}

/**
 * What the counter sends: notes, coins and slips. NOTHING ELSE. There is no field for an expected amount on purpose (D21):
 * the browser never has one before the server answers this request.
 */
export interface CashCountRequest {
  countKey: string;
  day: string;
  notes500: number;
  notes200: number;
  notes100: number;
  notes50: number;
  notes20: number;
  notes10: number;
  coins: string;
  cardSlip: string | null;
  upiSlip: string | null;
}

/** C# CashCountDto: a count and what was expected at that moment. */
export interface CashCount {
  id: number;
  businessDay: string;
  countNo: number;
  notes500: number;
  notes200: number;
  notes100: number;
  notes50: number;
  notes20: number;
  notes10: number;
  coins: number;
  counted: number;
  fromDay: string;
  prevClosingId: number | null;
  prevDay: string | null;
  opening: number;
  late: number;
  billsCash: number;
  refundsCash: number;
  otherIn: number;
  otherOut: number;
  /** Cash received on customers' accounts, and cash paid back or taken back by a correction (D24). */
  receiptsIn: number;
  receiptsOut: number;
  /** Cash paid to suppliers; and cash back from them: a payment taken back, or money they gave back (D27). */
  suppliersOut: number;
  suppliersIn: number;
  expected: number;
  difference: number;
  cardTotal: number;
  upiTotal: number;
  bankTotal: number;
  chequeTotal: number;
  cardSlip: number | null;
  upiSlip: number | null;
  createdAt: string;
  createdBy: string;
}

export interface CashSinceCount { bills: number; refunds: number; entries: number; receipts: number; suppliers: number; moneyBack: number }

/** C# CashSupplierPayment: cash to a supplier, never whose. The number is only in the day report. */
export interface CashSupplierPayment {
  id: number;
  /** Cash the supplier gave back; the ids of the two kinds are numbered apart. */
  isMoneyBack: boolean;
  day: string; paymentNo: string | null; amount: number; createdAt: string; createdBy: string; afterFirstCount: boolean; afterClosing: boolean;
}

/** What such a row is: paid, a payment taken back, money back, or money back that was undone. */
export const supplierCashText = (p: CashSupplierPayment): string =>
  p.isMoneyBack ? (p.amount < 0 ? 'CASH_MONEY_BACK_UNDONE' : 'CASH_MONEY_BACK') : p.amount < 0 ? 'CASH_SUPPLIER_PAID' : 'CASH_SUPPLIER_BACK';

/** C# CashSupplierCounts: how many, said before the count, which stays blind: never how much. */
export interface CashSupplierCounts { paid: number; takenBack: number; paidToday: number; takenBackToday: number; moneyBack: number; moneyBackUndone: number; moneyBackToday: number; moneyBackUndoneToday: number }

/** C# CashCountResult. */
export interface CashCountResult {
  count: CashCount;
  limit: number;
  reasonNeeded: boolean;
  firstDifference: number | null;
  entriesAfterFirstCount: CashEntry[];
  suppliersAfterFirstCount: CashSupplierPayment[];
  sinceCount: CashSinceCount;
  alreadySaved: boolean;
}

export interface CashClosing {
  id: number;
  businessDay: string;
  countId: number;
  reason: string | null;
  takenOut: number;
  carriedForward: number;
  createdAt: string;
  createdBy: string;
}

export interface CashCloseResult { closing: CashClosing; count: CashCountResult; alreadyClosed: boolean }

export interface CashClosedBy { day: string; by: string; at: string }

/** C# CashDayState. `latestCount` is null until somebody counted this day: then there is no expected amount at all. */
export interface CashDayState {
  day: string;
  today: string;
  closableDays: string[];
  fromDay: string;
  lastClosing: CashClosedBy | null;
  closed: CashClosedBy | null;
  openingAllowed: boolean;
  counts: number;
  latestCount: CashCountResult | null;
  todaysCashBills: number;
  todaysCashReceipts: number;
  suppliers: CashSupplierCounts;
}

export interface CashDayRow {
  businessDay: string;
  fromDay: string;
  counts: number;
  firstDifference: number | null;
  expected: number;
  counted: number;
  difference: number;
  late: number;
  cardDiff: number | null;
  upiDiff: number | null;
  entriesAfterFirstCount: number;
  closingId: number | null;
  reason: string | null;
  takenOut: number | null;
  carriedForward: number | null;
  closedBy: string | null;
  closedAt: string | null;
}

export interface CashDayReport { row: CashDayRow; counts: CashCount[]; closing: CashClosing | null; entries: CashEntry[]; suppliers: CashSupplierPayment[]; limit: number }

export interface CashEntryRequest {
  entryKey: string;
  kind?: CashKind;
  direction?: CashDirection;
  amount?: string;
  note: string | null;
  correctsId?: number;
}

const TIMEOUT_MS = 30_000;

/** Day close (D21). The screens show every message themselves, as the billing counter does. */
@Injectable({ providedIn: 'root' })
export class CashApi {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiBaseUrl}/cash`;

  day(day: string | null): Promise<CashDayState> {
    const query = day ? `?day=${day}` : '';
    return this.data(this.http.get<ApiResponse<CashDayState>>(`${this.url}/day${query}`, this.options()));
  }

  /** Safe to send again with the same countKey: the answer is the stored count. */
  count(body: CashCountRequest): Promise<CashCountResult> {
    return this.data(this.http.post<ApiResponse<CashCountResult>>(`${this.url}/counts`, body, this.options()));
  }

  /** Safe to send again with the same closeKey. */
  close(body: { closeKey: string; countId: number; reason: string | null; toBank: string | null; byOwner: string | null }): Promise<CashCloseResult> {
    return this.data(this.http.post<ApiResponse<CashCloseResult>>(`${this.url}/closings`, body, this.options()));
  }

  /** Safe to send again with the same entryKey. */
  addEntry(body: CashEntryRequest): Promise<{ entry: CashEntry; dayClosed: boolean; alreadySaved: boolean }> {
    return this.data(this.http.post<ApiResponse<{ entry: CashEntry; dayClosed: boolean; alreadySaved: boolean }>>(`${this.url}/movements`, body, this.options()));
  }

  entries(from: string | null, to: string | null): Promise<CashEntry[]> {
    return this.data(this.http.post<ApiResponse<CashEntry[]>>(`${this.url}/movements/list`, { from, to }, this.options()));
  }

  days(from: string | null, to: string | null): Promise<CashDayRow[]> {
    return this.data(this.http.post<ApiResponse<CashDayRow[]>>(`${this.url}/days/list`, { from, to }, this.options()));
  }

  report(day: string): Promise<CashDayReport> {
    return this.data(this.http.get<ApiResponse<CashDayReport>>(`${this.url}/days/${day}`, this.options()));
  }

  private async data<T>(call: Observable<ApiResponse<T>>): Promise<T> {
    return (await firstValueFrom(call)).data!;
  }

  private options() {
    return { context: new HttpContext().set(HANDLES_OWN_MESSAGES, true), timeout: TIMEOUT_MS };
  }
}
