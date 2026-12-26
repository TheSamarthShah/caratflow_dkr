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
  kind: 'BILL' | 'BILL_CANCEL';
  docNo: string;
  /** Null: another branch's bill. */
  billId: number | null;
  branchName: string;
  supplierBillNo: string;
  payBy: string | null;
  amount: number;
  balance: number;
}
export interface SupplierAccount {
  supplierId: number;
  name: string;
  partyCode: string;
  phone: string | null;
  today: string;
  /** Above 0 the shop owes the supplier. */
  balance: number;
  /** The same party as a customer (D24): above 0 they owe the shop. */
  customerBalance: number;
  lines: SupplierAccountLine[];
}

const TIMEOUT_MS = 20_000;

/** Suppliers' bills and accounts (D27). Its screens show every failure themselves, so nothing is toasted twice. */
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

  private async data<T>(call: Observable<ApiResponse<T>>): Promise<T> {
    return (await firstValueFrom(call)).data!;
  }

  private options() {
    return { context: new HttpContext().set(HANDLES_OWN_MESSAGES, true), timeout: TIMEOUT_MS };
  }
}
