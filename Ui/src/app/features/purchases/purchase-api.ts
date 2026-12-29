import { HttpClient, HttpContext } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { SaveObj } from '@cf/ui/core';
import { firstValueFrom, Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { HANDLES_OWN_MESSAGES } from '../../core/interceptors/handles-own-messages';
import { ApiResponse } from '../../core/models/api.model';

/** C# PurchaseSetup. */
export interface PurchaseSetup { today: string; gstPercent: number | null }

/** C# PurchaseSaveRequest: the screen's three parts, so the server's messages find their box. */
export interface PurchaseSaveRequest {
  saveKey: string;
  header: Record<string, unknown>;
  lines: SaveObj<Record<string, unknown>>;
  totals: Record<string, unknown>;
}

/** C# PurchaseBillDto. */
export interface PurchaseBill {
  id: number;
  billNo: string;
  enteredOn: string;
  enteredBy: string;
  supplierId: number;
  supplierName: string;
  supplierGstin: string | null;
  supplierBillNo: string;
  supplierBillDate: string;
  payBy: string | null;
  goodsAmount: number;
  otherAmount: number;
  gstAmount: number;
  gstKind: 'NONE' | 'INTRA' | 'INTER';
  roundOff: number;
  totalAmount: number;
  note: string | null;
  pieces: number;
  taggedPieces: number;
  closedPieces: number;
  netWt: number;
  cancelledOn: string | null;
  cancelledBy: string | null;
  cancelReason: string | null;
}
/** C# PurchaseLineDto. */
export interface PurchaseLine {
  id: number;
  lineNo: number;
  categoryName: string;
  purityCode: string;
  metalType: string;
  pieces: number;
  grossWt: number;
  stoneWt: number;
  netWt: number;
  fineWt: number;
  chargedPercent: number;
  chargedFineWt: number;
  ratePerGram: number | null;
  extraAmount: number;
  amount: number;
  taggedPieces: number;
  taggedNetWt: number;
  closedOn: string | null;
  closedBy: string | null;
  closeReason: string | null;
  closedPieces: number | null;
}
export interface PurchaseTag {
  id: number;
  tagNo: string;
  lineNo: number;
  grossWt: number;
  netWt: number;
  costAmount: number | null;
  status: string;
  /** Still this branch's piece, so its page can be opened. */
  here: boolean;
}
export interface PurchaseDetail { bill: PurchaseBill; lines: PurchaseLine[]; tags: PurchaseTag[] }
export interface PurchaseSaveAnswer { detail: PurchaseDetail; alreadySaved: boolean }
export interface PurchaseList { today: string; bills: PurchaseBill[] }

/** C# PurchaseLineForTag: what the tag screen takes from a line. */
export interface PurchaseLineForTag {
  lineId: number;
  lineNo: number;
  billId: number;
  billNo: string;
  supplierId: number;
  supplierName: string;
  categoryId: number;
  categoryName: string;
  purityId: number;
  purityCode: string;
  metalType: string;
  touchPercent: number;
  defaultMakingType: string | null;
  defaultMakingValue: number | null;
  pieces: number;
  piecesLeft: number;
  netWtLeft: number;
}

export interface SupplierAccountLine {
  id: number;
  day: string;
  kind: 'BILL' | 'BILL_CANCEL' | 'PAYMENT' | 'OPENING';
  /** Null on an opening balance. */
  docNo: string | null;
  /** Both null: another branch's document, or none. */
  billId: number | null;
  paymentId: number | null;
  branchName: string;
  supplierBillNo: string | null;
  payBy: string | null;
  mode: string | null;
  reference: string | null;
  chequeDate: string | null;
  /** An opening balance: the day it stood at. */
  stoodOn: string | null;
  note: string | null;
  /** This row takes another one back; or it was itself taken back. */
  takesBack: boolean;
  takenBack: boolean;
  amount: number;
  balance: number;
}
/** C# SupplierDebt: what still stands, in the order money on account pays it. */
export interface SupplierDebt {
  entryId: number;
  kind: 'BILL' | 'OPENING';
  docNo: string | null;
  billId: number | null;
  supplierBillNo: string | null;
  branchName: string;
  payBy: string | null;
  amount: number;
  due: number;
}
export interface SupplierAccount {
  supplierId: number;
  name: string;
  partyCode: string;
  phone: string | null;
  /** Not an active supplier: the account can only be read. */
  isActive: boolean;
  today: string;
  /** Above 0 the shop owes the supplier; below 0 it has paid ahead. */
  balance: number;
  /** The same party as a customer (D24): above 0 they owe the shop. */
  customerBalance: number;
  /** Given to them in cash today, all branches; above `cashLimit` the shop is warned. */
  cashToday: number;
  cashLimit: number;
  hasOpening: boolean;
  open: SupplierDebt[];
  lines: SupplierAccountLine[];
}

/** Amounts travel as text with two decimals, so no binary number is ever sent. */
export interface SupplierPaymentRequest {
  saveKey: string;
  supplierId: number;
  mode: string;
  amount: string;
  reference: string | null;
  chequeDate: string | null;
  note: string | null;
  bills: { entryId: number; amount: string; due: string }[];
  /** The two sums somebody has said yes to, as they were shown; null when there was nothing to ask. */
  advance: string | null;
  cashDayTotal: string | null;
}
export interface SupplierPayment {
  id: number;
  paymentNo: string;
  day: string;
  supplierId: number;
  supplierName: string;
  supplierGstin: string | null;
  supplierPhone: string | null;
  mode: string;
  amount: number;
  reference: string | null;
  chequeDate: string | null;
  note: string | null;
  cashDayTotal: number | null;
  correctsId: number | null;
  correctsNo: string | null;
  correctedById: number | null;
  correctedByNo: string | null;
  balanceAfter: number;
  parts: { entryId: number; kind: 'BILL' | 'OPENING'; docNo: string | null; supplierBillNo: string | null; amount: number }[];
  seller: { name: string; legalName: string | null; address: string; phone: string | null; gstin: string | null };
  createdAt: string;
  createdBy: string;
  copies: number;
}
export interface SupplierPaymentAnswer { payment: SupplierPayment; alreadySaved: boolean; different: boolean }
export interface SupplierPaymentPrint { copyNo: number; printedAt: string; printedBy: string; payment: SupplierPayment }

export interface SupplierPaymentListRequest { show: 'DAYS' | 'CHEQUES'; from: string | null; to: string | null; mode: string | null; supplierId: number | null }
export interface SupplierPaymentRow {
  id: number;
  day: string;
  paymentNo: string;
  supplierId: number;
  supplierName: string;
  mode: string;
  reference: string | null;
  chequeDate: string | null;
  /** Below 0: this row takes a payment back. */
  amount: number;
  createdBy: string;
  correctsNo: string | null;
  correctedByNo: string | null;
}
export interface SupplierPaymentList {
  today: string;
  from: string;
  to: string;
  rows: SupplierPaymentRow[];
  sums: { mode: string; payments: number; paid: number; takenBack: number }[];
}

export type DueShow = 'BILL' | 'SUPPLIER' | 'ADVANCE';
export type DueWhen = 'OVERDUE' | 'SOON' | 'LATER' | 'NONE';
export interface SupplierDueRequest { show: DueShow; when: DueWhen | null; text: string | null; allBranches: boolean; page: { index: number; size: number } }
/** C# SupplierDueBill, SupplierDueRow and SupplierAdvanceRow: only the list asked for is filled. */
export interface SupplierDueAnswer {
  today: string;
  sums: { when: DueWhen; debts: number; amount: number }[];
  total: number;
  bills: (SupplierDebt & { supplierId: number; supplierName: string; isActive: boolean; when: DueWhen; days: number | null })[];
  suppliers: {
    supplierId: number; partyCode: string; supplierName: string; phone: string | null; isActive: boolean; overdue: number; soon: number; later: number; noDay: number;
    due: number; firstPayBy: string | null;
  }[];
  advances: { supplierId: number; partyCode: string; supplierName: string; phone: string | null; isActive: boolean; advance: number; lastPaid: string | null }[];
}
export interface SupplierOpeningRequest { saveKey: string; weOwe: boolean; amount: string; stoodOn: string; payBy: string | null; note: string | null }

const TIMEOUT_MS = 20_000;

/** Suppliers' bills, payments and accounts (D27). Its screens show every failure themselves, so nothing is toasted twice. */
@Injectable({ providedIn: 'root' })
export class PurchaseApi {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiBaseUrl}/purchases`;

  setup(): Promise<PurchaseSetup> {
    return this.data(this.http.get<ApiResponse<PurchaseSetup>>(`${this.url}/setup`, this.options()));
  }

  /** Safe to send again with the same saveKey. */
  save(body: PurchaseSaveRequest): Promise<PurchaseSaveAnswer> {
    return this.data(this.http.post<ApiResponse<PurchaseSaveAnswer>>(this.url, body, this.options()));
  }

  list(body: { show: 'OPEN' | 'ALL'; from: string | null; to: string | null }): Promise<PurchaseList> {
    return this.data(this.http.post<ApiResponse<PurchaseList>>(`${this.url}/list`, body, this.options()));
  }

  get(id: number): Promise<PurchaseDetail> {
    return this.data(this.http.get<ApiResponse<PurchaseDetail>>(`${this.url}/${id}`, this.options()));
  }

  /** Both are safe to send again with the same reason. */
  cancel(id: number, reason: string): Promise<PurchaseDetail> {
    return this.data(this.http.post<ApiResponse<PurchaseDetail>>(`${this.url}/${id}/cancel`, { reason }, this.options()));
  }

  closeLine(lineId: number, reason: string): Promise<PurchaseDetail> {
    return this.data(this.http.post<ApiResponse<PurchaseDetail>>(`${this.url}/lines/${lineId}/close`, { reason }, this.options()));
  }

  line(lineId: number): Promise<PurchaseLineForTag> {
    return this.data(this.http.get<ApiResponse<PurchaseLineForTag>>(`${this.url}/lines/${lineId}`, this.options()));
  }

  account(supplierId: number): Promise<SupplierAccount> {
    return this.data(this.http.get<ApiResponse<SupplierAccount>>(`${this.url}/accounts/${supplierId}`, this.options()));
  }

  // Every write below is safe to send again with the same saveKey.

  pay(body: SupplierPaymentRequest): Promise<SupplierPaymentAnswer> {
    return this.data(this.http.post<ApiResponse<SupplierPaymentAnswer>>(`${this.url}/payments`, body, this.options()));
  }

  takeBack(id: number, body: { saveKey: string; note: string }): Promise<SupplierPaymentAnswer> {
    return this.data(this.http.post<ApiResponse<SupplierPaymentAnswer>>(`${this.url}/payments/${id}/correct`, body, this.options()));
  }

  saveOpening(supplierId: number, body: SupplierOpeningRequest): Promise<SupplierAccount> {
    return this.data(this.http.post<ApiResponse<SupplierAccount>>(`${this.url}/accounts/${supplierId}/opening`, body, this.options()));
  }

  takeOpeningBack(supplierId: number, body: { saveKey: string; note: string }): Promise<SupplierAccount> {
    return this.data(this.http.post<ApiResponse<SupplierAccount>>(`${this.url}/accounts/${supplierId}/opening/correct`, body, this.options()));
  }

  /** NOT safe to send again: every call is one more copy. */
  print(id: number): Promise<SupplierPaymentPrint> {
    return this.data(this.http.post<ApiResponse<SupplierPaymentPrint>>(`${this.url}/payments/${id}/print`, {}, this.options()));
  }

  payment(id: number): Promise<SupplierPayment> {
    return this.data(this.http.get<ApiResponse<SupplierPayment>>(`${this.url}/payments/${id}`, this.options()));
  }

  payments(body: SupplierPaymentListRequest): Promise<SupplierPaymentList> {
    return this.data(this.http.post<ApiResponse<SupplierPaymentList>>(`${this.url}/payments/list`, body, this.options()));
  }

  /** One page of what is due; `count` is how many rows there are in all. */
  async due(body: SupplierDueRequest): Promise<SupplierDueAnswer & { count: number }> {
    const answer = await firstValueFrom(this.http.post<ApiResponse<SupplierDueAnswer>>(`${this.url}/due`, body, this.options()));
    return { ...answer.data!, count: answer.pagination?.totalCount ?? 0 };
  }

  private async data<T>(call: Observable<ApiResponse<T>>): Promise<T> {
    return (await firstValueFrom(call)).data!;
  }

  private options() {
    return { context: new HttpContext().set(HANDLES_OWN_MESSAGES, true), timeout: TIMEOUT_MS };
  }
}
