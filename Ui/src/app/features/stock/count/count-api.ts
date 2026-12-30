import { HttpClient, HttpContext } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { GridQuery } from '@cf/ui/core';
import { firstValueFrom, Observable } from 'rxjs';
import { environment } from '../../../../environments/environment';
import { BACKGROUND_REQUEST } from '../../../core/interceptors/background-request';
import { HANDLES_OWN_MESSAGES } from '../../../core/interceptors/handles-own-messages';
import { ApiResponse } from '../../../core/models/api.model';

export type CountStatus = 'OPEN' | 'CLOSED' | 'CANCELLED';
export type CountOutcome = 'FOUND' | 'MISSING' | 'TO_CHECK' | 'LEFT' | 'UNEXPECTED';
export type ScanAnswerKind = 'FOUND' | 'SOLD' | 'REMOVED' | 'SENT_BACK' | 'OTHER_BRANCH' | 'OTHER_CATEGORY' | 'UNKNOWN';

/** C# OpenStockCount: how many were scanned, never how many are expected. */
export interface OpenCount {
  id: number;
  categoryName: string | null;
  startedOn: string;
  startedAt: string;
  startedBy: string;
  fromEarlierDay: boolean;
  scanned: number;
  scannedByMe: number;
}

export interface ScanRequest { scanKey: string; code: string; typed: boolean; waitedMs: number }

/** C# StockCountScanAnswer. Another branch's piece has only its code. */
export interface ScanAnswer {
  code: string;
  answer: ScanAnswerKind;
  repeat: boolean;
  firstBy: string | null;
  firstAt: string | null;
  categoryName: string | null;
  purityCode: string | null;
  grossWt: number | null;
  billNo: string | null;
  removedReason: string | null;
}

export interface CountHead {
  id: number;
  categoryName: string | null;
  status: CountStatus;
  startedOn: string;
  startedAt: string;
  startedBy: string;
  endedOn: string | null;
  endedAt: string | null;
  endedBy: string | null;
  cancelReason: string | null;
  fromEarlierDay: boolean;
}

export interface CountTotal { outcome: CountOutcome; purityCode: string | null; pieces: number; grossWt: number; netWt: number; fineWt: number }
export interface CountScanner { name: string; pieces: number; lastAt: string }

/** C# StockCountDto. Everything but `head` is null while the count is open, for someone who may not close it. */
export interface CountDto {
  head: CountHead;
  totals: readonly CountTotal[] | null;
  typed: number | null;
  moved: number | null;
  /** Found pieces whose label had been printed more than once when the count ended (D26). */
  relabelled: number | null;
  scanners: readonly CountScanner[] | null;
}

export interface CountListItem extends Omit<CountHead, 'startedOn' | 'endedOn'> {
  missing: number | null;
  toCheck: number | null;
  unexpected: number | null;
}

export interface CountPiece {
  code: string;
  outcome: CountOutcome;
  why: string | null;
  moved: boolean;
  typed: boolean;
  tagId: number | null;
  categoryName: string | null;
  purityCode: string | null;
  grossWt: number | null;
  netWt: number | null;
  fineWt: number | null;
  scannedAt: string | null;
  scannedBy: string | null;
  movementType: string | null;
  movementAt: string | null;
  movementBy: string | null;
  movementReason: string | null;
  movementBillNo: string | null;
  sinceType: string | null;
  sinceAt: string | null;
  sinceBillNo: string | null;
  estimates: string | null;
  /** Labels printed until the count ended (D26); null: not known. */
  labelPrints: number | null;
  labelLastAt: string | null;
  labelLastBy: string | null;
}

export interface Page<T> { rows: T[]; total: number }

/** A scan waits at most this long for its answer; then it is kept and sent again with the same key. */
export const SCAN_TIMEOUT_MS = 10_000;
/** Closing works out the whole result. */
const TIMEOUT_MS = 30_000;

/** Stock counts (D20). The screens show every message themselves, as the billing counter does (SalesApi). */
@Injectable({ providedIn: 'root' })
export class CountApi {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiBaseUrl}/stock/counts`;

  async open(): Promise<OpenCount | null> {
    return (await this.data(this.http.get<ApiResponse<{ count: OpenCount | null }>>(`${this.url}/open`, this.options(TIMEOUT_MS, true)))).count;
  }

  /** Safe to send again: the same scanKey is the same scan, and answers what was stored. */
  scan(id: number, body: ScanRequest): Promise<ScanAnswer> {
    return this.data(this.http.post<ApiResponse<ScanAnswer>>(`${this.url}/${id}/scans`, body, this.options(SCAN_TIMEOUT_MS, true)));
  }

  start(categoryId: number | null): Promise<CountDto> {
    return this.data(this.http.post<ApiResponse<CountDto>>(`${this.url}/start`, { categoryId }, this.options()));
  }

  /** Safe to send again: a count that is already ended this way answers its stored result. */
  end(id: number, how: 'close' | 'cancel', reason: string | null): Promise<{ count: CountDto; alreadyEnded: boolean }> {
    return this.data(this.http.post<ApiResponse<{ count: CountDto; alreadyEnded: boolean }>>(`${this.url}/${id}/${how}`, { reason }, this.options()));
  }

  get(id: number, background = false): Promise<CountDto> {
    return this.data(this.http.get<ApiResponse<CountDto>>(`${this.url}/${id}`, this.options(TIMEOUT_MS, background)));
  }

  list(query: GridQuery): Promise<Page<CountListItem>> {
    return this.page(this.http.post<ApiResponse<CountListItem[]>>(`${this.url}/list`, { sort: query.sort, page: query.page }, this.options()));
  }

  /** `group`: an outcome, TYPED, MOVED or RELABELLED; null = every piece that is not plainly found (the print). */
  pieces(id: number, group: string | null, query: Pick<GridQuery, 'sort' | 'page'>): Promise<Page<CountPiece>> {
    return this.page(this.http.post<ApiResponse<CountPiece[]>>(`${this.url}/${id}/pieces`, { group, sort: query.sort, page: query.page }, this.options()));
  }

  private async data<T>(call: Observable<ApiResponse<T>>): Promise<T> {
    return (await firstValueFrom(call)).data!;
  }

  private async page<T>(call: Observable<ApiResponse<T[]>>): Promise<Page<T>> {
    const res = await firstValueFrom(call);
    return { rows: res.data ?? [], total: res.pagination?.totalCount ?? 0 };
  }

  /** `background`: the loading bar does not move for it. */
  private options(timeout = TIMEOUT_MS, background = false) {
    return { context: new HttpContext().set(HANDLES_OWN_MESSAGES, true).set(BACKGROUND_REQUEST, background), timeout };
  }
}
