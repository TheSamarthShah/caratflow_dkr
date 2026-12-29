import { HttpClient, HttpContext } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { firstValueFrom, Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { HANDLES_OWN_MESSAGES } from '../../core/interceptors/handles-own-messages';
import { ApiResponse } from '../../core/models/api.model';
import type { InvoiceSeller } from '../sales/bill/bill-model';

/** Customers' accounts (D24), as the API answers them (C# AccountModels, ReceiptModels, OwingList). */
export type EntryKind = 'OPENING' | 'BILL' | 'BILL_VOID' | 'RECEIPT' | 'PAID_BACK';

/** Another customer record with the same phone. `name` null: it belongs to another branch. */
export interface SamePhone { name: string | null; partyCode: string | null; balance: number }

/** `balance` above 0: the customer owes; below 0: the shop holds their credit. */
export interface AccountBrief { partyId: number; balance: number; creditLimit: number; owesSince: string | null; samePhone: SamePhone[] }

export interface AccountLine {
  id: number;
  day: string;
  kind: EntryKind;
  docNo: string | null;
  mode: string | null;
  branchName: string;
  amount: number;
  /** The running balance after this row. */
  balance: number;
  /** Only of this branch: another branch's bill or receipt can't be opened here. */
  invoiceId: number | null;
  receiptId: number | null;
  correctsId: number | null;
  correctedById: number | null;
  owedSince: string | null;
  note: string | null;
  createdAt: string;
  createdBy: string;
  /** An opening advance: how much of it came in cash. */
  cashPart: number;
}

/** `id`: the account row, which is what a receipt names. */
export interface OpenDebt { id: number; kind: EntryKind; docNo: string | null; branchName: string; since: string; days: number; amount: number; due: number }

export interface Account {
  partyId: number;
  partyCode: string;
  name: string;
  phone: string | null;
  address: string | null;
  creditLimit: number;
  balance: number;
  today: string;
  /** The same party as a supplier (D27): above 0 the shop owes them. Null: none, or the role may not see purchases. */
  supplierBalance?: number | null;
  lines: AccountLine[];
  /** Oldest first: the order in which money on account pays them. */
  open: OpenDebt[];
  samePhone: SamePhone[];
}

/** Amounts travel as text with two decimals, so no binary number is ever sent. */
export interface ReceiptRequest {
  receiptKey: string;
  partyId: number;
  mode: string;
  amount: string;
  reference: string | null;
  note: string | null;
  /** `due`: what the screen showed. If it moved meanwhile the server saves nothing. */
  bills: { entryId: number; amount: string; due: string }[];
  keepAsCredit: boolean;
}
export type PayBackRequest = Omit<ReceiptRequest, 'bills' | 'keepAsCredit'>;

export interface Receipt {
  id: number;
  receiptNo: string;
  receiptDate: string;
  kind: 'RECEIPT' | 'PAID_BACK';
  direction: 'IN' | 'OUT';
  partyId: number;
  partyName: string;
  partyPhone: string | null;
  mode: string;
  amount: number;
  reference: string | null;
  note: string | null;
  correctsId: number | null;
  correctsNo: string | null;
  correctedById: number | null;
  correctedByNo: string | null;
  balanceAfter: number;
  parts: { entryId: number; kind: EntryKind; docNo: string | null; since: string; amount: number }[];
  seller: InvoiceSeller;
  createdAt: string;
  createdBy: string;
  /** How often its print was opened. */
  copies: number;
}
/** `copyNo` 1 is the original; later ones are reprints, and the paper says so. */
export interface ReceiptPrint { copyNo: number; printedAt: string; printedBy: string; receipt: Receipt }
/** `different`: this key was saved before with other content, and `receipt` is that one. */
export interface ReceiptAnswer { receipt: Receipt; alreadySaved: boolean; different: boolean }

/** `owes`: in the list of credits, what the shop holds for the customer. Always above 0. */
export interface OwingRow {
  partyId: number; partyCode: string; name: string; phone: string | null; owes: number; since: string; days: number; lastPaid: string | null;
}
export interface OwingAnswer { rows: OwingRow[]; customers: number; total: number; today: string }

const TIMEOUT_MS = 20_000;

/** The screens show every message themselves, as the billing counter does. Names and phones only travel in bodies. */
@Injectable({ providedIn: 'root' })
export class UdhaarApi {
  private readonly http = inject(HttpClient);
  private readonly accounts = `${environment.apiBaseUrl}/accounts`;
  private readonly receipts = `${environment.apiBaseUrl}/receipts`;

  brief(partyId: number): Promise<AccountBrief> {
    return this.data(this.http.get<ApiResponse<AccountBrief>>(`${this.accounts}/${partyId}/brief`, this.options()));
  }

  account(partyId: number): Promise<Account> {
    return this.data(this.http.get<ApiResponse<Account>>(`${this.accounts}/${partyId}`, this.options()));
  }

  /** Sent again after a lost answer it answers the account as it is: there is one opening balance per customer. */
  saveOpening(partyId: number, body: { owes: boolean; amount: string; since: string; note: string | null; cash: string | null }): Promise<Account> {
    return this.data(this.http.post<ApiResponse<Account>>(`${this.accounts}/${partyId}/opening`, body, this.options()));
  }

  correctOpening(partyId: number, note: string): Promise<Account> {
    return this.data(this.http.post<ApiResponse<Account>>(`${this.accounts}/${partyId}/opening/correct`, { note }, this.options()));
  }

  owing(body: { credit: boolean; text: string | null; minDays: number | null; page: { index: number; size: number } }): Promise<OwingAnswer> {
    return this.data(this.http.post<ApiResponse<OwingAnswer>>(`${this.accounts}/owing`, body, this.options()));
  }

  /** Safe to send again with the same receiptKey, like the next two. */
  receive(body: ReceiptRequest): Promise<ReceiptAnswer> {
    return this.data(this.http.post<ApiResponse<ReceiptAnswer>>(this.receipts, body, this.options()));
  }

  payBack(body: PayBackRequest): Promise<ReceiptAnswer> {
    return this.data(this.http.post<ApiResponse<ReceiptAnswer>>(`${this.receipts}/pay-back`, body, this.options()));
  }

  correct(id: number, body: { receiptKey: string; note: string }): Promise<ReceiptAnswer> {
    return this.data(this.http.post<ApiResponse<ReceiptAnswer>>(`${this.receipts}/${id}/correct`, body, this.options()));
  }

  /** Counts one more copy each time: never sent again by itself. */
  print(id: number): Promise<ReceiptPrint> {
    return this.data(this.http.post<ApiResponse<ReceiptPrint>>(`${this.receipts}/${id}/print`, {}, this.options()));
  }

  receipt(id: number): Promise<Receipt> {
    return this.data(this.http.get<ApiResponse<Receipt>>(`${this.receipts}/${id}`, this.options()));
  }

  private async data<T>(call: Observable<ApiResponse<T>>): Promise<T> {
    return (await firstValueFrom(call)).data!;
  }

  private options() {
    return { context: new HttpContext().set(HANDLES_OWN_MESSAGES, true), timeout: TIMEOUT_MS };
  }
}
