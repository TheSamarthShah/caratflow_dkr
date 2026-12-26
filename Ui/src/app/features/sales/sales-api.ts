import { HttpClient, HttpContext } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { GridQuery } from '@cf/ui/core';
import { firstValueFrom, map, Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { HANDLES_OWN_MESSAGES } from '../../core/interceptors/handles-own-messages';
import { ApiResponse } from '../../core/models/api.model';
import { BillOnAccount, DraftListItem, InvoiceDto, InvoiceRequest, InvoiceResponse, ScannedTag, VoidRequest } from './bill/bill-model';
import type { InvoicePrint } from './bill-print/print-model';
import type { EstimateDto, EstimateForBill, EstimatePrint, EstimateRequest } from './estimate/estimate-model';

export { failureOf, serverErrorText, type ApiFailure } from '../../core/data/api-failure';

/** A counter can't wait longer than this for one answer; after it the call counts as unanswered (status 0). */
export const BILL_TIMEOUT_MS = 20_000;

/**
 * The billing counter's calls. The screen shows every message itself, so each call opts out of the global toasts
 * and dialogs (HANDLES_OWN_MESSAGES). Uses HttpClient, not ApiService, because it needs that context, a timeout and
 * DELETE. providedIn 'root' still lands in the sales chunk, as only sales code imports it.
 */
@Injectable({ providedIn: 'root' })
export class SalesApi {
  private readonly http = inject(HttpClient);
  private readonly bills = `${environment.apiBaseUrl}/sales/invoices`;
  private readonly estimates = `${environment.apiBaseUrl}/sales/estimates`;
  private readonly tags = `${environment.apiBaseUrl}/stock/tags`;

  /** An Observable, not a Promise: unsubscribing cancels the request when a newer one replaces it. */
  calculate(body: InvoiceRequest): Observable<InvoiceResponse> {
    return this.http.post<ApiResponse<InvoiceResponse>>(`${this.bills}/calculate`, body, this.options()).pipe(map((r) => r.data!));
  }

  save(body: InvoiceRequest): Promise<InvoiceResponse> {
    return this.data(this.http.post<ApiResponse<InvoiceResponse>>(`${this.bills}/save`, body, this.options()));
  }

  post(id: number, rowVersion: number): Promise<{ bill: InvoiceDto; alreadyPosted: boolean }> {
    return this.data(this.http.post<ApiResponse<{ bill: InvoiceDto; alreadyPosted: boolean }>>(
      `${this.bills}/${id}/post`, { rowVersion }, this.options()));
  }

  /**
   * Voids a POSTED bill (D18 "Void"). Safe to send again: the same void by the same user answers `alreadyVoided`; an
   * earlier void by anyone else, or with other refunds, is refused (409 INVOICE_ALREADY_VOIDED), never a success.
   */
  void(id: number, body: VoidRequest): Promise<{ bill: InvoiceDto; alreadyVoided: boolean }> {
    return this.data(this.http.post<ApiResponse<{ bill: InvoiceDto; alreadyVoided: boolean }>>(
      `${this.bills}/${id}/void`, body, this.options()));
  }

  /** A POSTED bill with a rest on udhaar as it stands today (D24); null for every other bill. Counts no copy. */
  onAccount(id: number): Promise<BillOnAccount | null> {
    return this.data(this.http.get<ApiResponse<BillOnAccount | null>>(`${this.bills}/${id}/on-account`, this.options()));
  }

  /** Records the next copy of a POSTED or VOID bill and answers it with the bill as stored. Each call is one more copy. */
  print(id: number): Promise<InvoicePrint> {
    return this.data(this.http.post<ApiResponse<InvoicePrint>>(`${this.bills}/${id}/print`, {}, this.options()));
  }

  get(id: number): Promise<InvoiceDto> {
    return this.data(this.http.get<ApiResponse<InvoiceDto>>(`${this.bills}/${id}`, this.options()));
  }

  /**
   * Saves an estimate (D19). Safe to send again with the same `saveKey`: the server keeps one estimate per key and
   * answers a repeat with the one already saved.
   */
  saveEstimate(body: EstimateRequest): Promise<{ estimate: EstimateDto; alreadySaved: boolean }> {
    return this.data(this.http.post<ApiResponse<{ estimate: EstimateDto; alreadySaved: boolean }>>(`${this.estimates}/save`, body, this.options()));
  }

  estimate(id: number): Promise<EstimateDto> {
    return this.data(this.http.get<ApiResponse<EstimateDto>>(`${this.estimates}/${id}`, this.options()));
  }

  /** The estimate with the sums its page prints. Nothing is counted: an estimate has no copies. */
  estimatePrint(id: number): Promise<EstimatePrint> {
    return this.data(this.http.get<ApiResponse<EstimatePrint>>(`${this.estimates}/${id}/print`, this.options()));
  }

  /** What a new bill starts from. Reads only: nothing is reserved or written. */
  estimateForBill(id: number): Promise<EstimateForBill> {
    return this.data(this.http.get<ApiResponse<EstimateForBill>>(`${this.estimates}/${id}/for-bill`, this.options()));
  }

  async drafts(query: GridQuery): Promise<{ rows: DraftListItem[]; total: number }> {
    const res = await firstValueFrom(this.http.post<ApiResponse<DraftListItem[]>>(`${this.bills}/drafts/list`, query, this.options()));
    return { rows: res.data ?? [], total: res.pagination?.totalCount ?? 0 };
  }

  async deleteDraft(id: number, rowVersion: number): Promise<void> {
    await firstValueFrom(this.http.delete(`${this.bills}/${id}`, { ...this.options(), params: { rowVersion } }));
  }

  tagByNo(tagNo: string): Promise<ScannedTag> {
    return this.data(this.http.get<ApiResponse<ScannedTag>>(`${this.tags}/by-no/${encodeURIComponent(tagNo)}`, this.options()));
  }

  tag(id: number): Promise<ScannedTag> {
    return this.data(this.http.get<ApiResponse<ScannedTag>>(`${this.tags}/${id}`, this.options()));
  }

  private async data<T>(call: Observable<ApiResponse<T>>): Promise<T> {
    return (await firstValueFrom(call)).data!;
  }

  /** `timeout` (an HttpClient option): the browser gives up after this many ms and the call fails with status 0. */
  private options() {
    return { context: new HttpContext().set(HANDLES_OWN_MESSAGES, true), timeout: BILL_TIMEOUT_MS };
  }
}
