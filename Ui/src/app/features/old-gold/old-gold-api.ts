import { HttpClient, HttpContext } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { firstValueFrom, Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { HANDLES_OWN_MESSAGES } from '../../core/interceptors/handles-own-messages';
import { ApiResponse } from '../../core/models/api.model';

export type OldGoldPlace = 'COUNTER' | 'SAFE' | 'MISSING' | 'RETURNED' | 'SENT' | 'MELTED' | 'SOLD' | 'USED';
/** GONE: melted, sold or used. */
export type OldGoldShow = 'OPEN' | 'DIFFERENCE' | 'SAFE' | 'SENT' | 'GONE' | 'RETURNED' | 'ALL';

/**
 * C# OldGoldWaiting: a packet to be weighed. There is NO weight, touch or value in it on purpose (D22): the second person
 * must not know what the cashier typed, and what the browser never gets it can't show.
 */
export interface OldGoldWaiting {
  id: number;
  lotNo: string;
  metalType: string;
  takenOn: string;
  takenBy: string | null;
  mine: boolean;
  missing: boolean;
}

/** What the second person found, and nothing else. */
export interface OldGoldCheckRequest {
  checkKey: string;
  lotId: number;
  found: boolean;
  grossWt: string | null;
  lessWt: string | null;
  touchPercent: string | null;
}

/** C# OldGoldCheckDto. Differences are weighed minus bill: below 0 the shop paid for more than it got. */
export interface OldGoldCheck {
  id: number;
  checkNo: number;
  found: boolean;
  grossWt: number | null;
  lessWt: number | null;
  netWt: number | null;
  touchPercent: number | null;
  fineWt: number | null;
  grossDiffWt: number;
  fineDiffWt: number;
  diffAmount: number;
  limitAmount: number;
  needsReason: boolean;
  samePerson: boolean;
  checkedAt: string;
  checkedBy: string;
  reason: string | null;
}

/** C# OldGoldLotDto: the bill's figures, and the latest weighing if there is one. */
export interface OldGoldLot {
  id: number;
  lotNo: string;
  /** The bill it came with; null: a bar, melted from `fromBatchId`. */
  invoiceId: number | null;
  fromBatchId: number | null;
  /** The batch it was last sent out with. */
  sentBatchId: number | null;
  useReason: string | null;
  takenOn: string;
  takenBy: string | null;
  description: string;
  metalType: string;
  grossWt: number;
  lessWt: number;
  netWt: number;
  touchPercent: number;
  fineWt: number;
  amount: number;
  place: OldGoldPlace;
  checks: number;
  checkedBy: string | null;
  fineDiffWt: number | null;
  diffAmount: number | null;
  firstDiffAmount: number | null;
  reasonMissing: boolean;
  samePerson: boolean;
}

export interface OldGoldCheckResult { lot: OldGoldLot; check: OldGoldCheck; alreadySaved: boolean }
export interface OldGoldPerson { name: string | null; packets: number; amount: number; open: number; diffAmount: number }
export interface OldGoldList { lots: OldGoldLot[]; people: OldGoldPerson[] }
export interface OldGoldMove { fromPlace: OldGoldPlace | null; toPlace: OldGoldPlace; movedAt: string; movedBy: string | null }
export interface OldGoldDetail { lot: OldGoldLot; checks: OldGoldCheck[]; moves: OldGoldMove[] }

/** C# OldGoldSafeLot: weights are its last weighing, which is what must come back. */
export interface OldGoldSafeLot {
  id: number;
  lotNo: string;
  metalType: string;
  takenOn: string;
  description: string;
  bar: boolean;
  grossWt: number;
  fineWt: number;
  amount: number;
}
export interface OldGoldSafe { today: string; youngDays: number; lots: OldGoldSafeLot[] }

export interface OldGoldSendRequest { batchKey: string; partyId: number; lotIds: number[]; paperNo: string | null; note: string | null }

export type OldGoldOutcome = 'MELTED' | 'SOLD' | 'BACK';
/** C# OldGoldBatchDto. `outcome` null: still out. */
export interface OldGoldBatch {
  id: number;
  batchNo: string;
  partyName: string;
  metalType: string;
  sentOn: string;
  sentBy: string;
  paperNo: string | null;
  note: string | null;
  packets: number;
  grossWt: number;
  fineWt: number;
  amount: number;
  outcome: OldGoldOutcome | null;
  doneOn: string | null;
  doneBy: string | null;
  barWt: number | null;
  touchPercent: number | null;
  fineBackWt: number | null;
  /** Expected minus came back; below 0 more came back than expected. */
  lossWt: number | null;
  lossPercent: number | null;
  charges: number | null;
  saleAmount: number | null;
  resultPaperNo: string | null;
  resultNote: string | null;
  barNo: string | null;
}
export interface OldGoldReceiver { name: string; batches: number; expectedWt: number; backWt: number; lossWt: number; lossPercent: number | null }
export interface OldGoldBatchList { today: string; batches: OldGoldBatch[]; receivers: OldGoldReceiver[] }
export interface OldGoldBatchLot { lotId: number; lotNo: string; takenOn: string; grossWt: number; fineWt: number; amount: number }
export interface OldGoldBatchDetail { batch: OldGoldBatch; lots: OldGoldBatchLot[] }
export interface OldGoldBatchAnswer { detail: OldGoldBatchDetail; alreadySaved: boolean }
export interface OldGoldResultRequest {
  resultKey: string;
  outcome: OldGoldOutcome;
  barWt: string | null;
  touchPercent: string | null;
  charges: string | null;
  saleAmount: string | null;
  paperNo: string | null;
  note: string | null;
}

const TIMEOUT_MS = 20_000;

/** The old gold book (D22). The screens show every message themselves. */
@Injectable({ providedIn: 'root' })
export class OldGoldApi {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiBaseUrl}/old-gold`;

  waiting(): Promise<OldGoldWaiting[]> {
    return this.data(this.http.get<ApiResponse<OldGoldWaiting[]>>(`${this.url}/waiting`, this.options()));
  }

  /** Safe to send again with the same checkKey. */
  check(body: OldGoldCheckRequest): Promise<OldGoldCheckResult> {
    return this.data(this.http.post<ApiResponse<OldGoldCheckResult>>(`${this.url}/checks`, body, this.options()));
  }

  /** Safe to send again with the same reason. */
  reason(checkId: number, reason: string): Promise<OldGoldCheck> {
    return this.data(this.http.post<ApiResponse<OldGoldCheck>>(`${this.url}/checks/${checkId}/reason`, { reason }, this.options()));
  }

  list(body: { show: OldGoldShow; from: string | null; to: string | null }): Promise<OldGoldList> {
    return this.data(this.http.post<ApiResponse<OldGoldList>>(`${this.url}/list`, body, this.options()));
  }

  get(id: number): Promise<OldGoldDetail> {
    return this.data(this.http.get<ApiResponse<OldGoldDetail>>(`${this.url}/${id}`, this.options()));
  }

  safe(): Promise<OldGoldSafe> {
    return this.data(this.http.get<ApiResponse<OldGoldSafe>>(`${this.url}/safe`, this.options()));
  }

  /** Safe to send again with the same batchKey. */
  send(body: OldGoldSendRequest): Promise<OldGoldBatchAnswer> {
    return this.data(this.http.post<ApiResponse<OldGoldBatchAnswer>>(`${this.url}/batches`, body, this.options()));
  }

  batches(body: { show: 'OUT' | 'ALL'; from: string | null; to: string | null }): Promise<OldGoldBatchList> {
    return this.data(this.http.post<ApiResponse<OldGoldBatchList>>(`${this.url}/batches/list`, body, this.options()));
  }

  batch(id: number): Promise<OldGoldBatchDetail> {
    return this.data(this.http.get<ApiResponse<OldGoldBatchDetail>>(`${this.url}/batches/${id}`, this.options()));
  }

  /** Safe to send again with the same resultKey. */
  finish(id: number, body: OldGoldResultRequest): Promise<OldGoldBatchAnswer> {
    return this.data(this.http.post<ApiResponse<OldGoldBatchAnswer>>(`${this.url}/batches/${id}/result`, body, this.options()));
  }

  /** Taken out of the safe for something else. Safe to send again with the same reason. */
  use(id: number, reason: string): Promise<OldGoldDetail> {
    return this.data(this.http.post<ApiResponse<OldGoldDetail>>(`${this.url}/${id}/use`, { reason }, this.options()));
  }

  private async data<T>(call: Observable<ApiResponse<T>>): Promise<T> {
    return (await firstValueFrom(call)).data!;
  }

  private options() {
    return { context: new HttpContext().set(HANDLES_OWN_MESSAGES, true), timeout: TIMEOUT_MS };
  }
}
