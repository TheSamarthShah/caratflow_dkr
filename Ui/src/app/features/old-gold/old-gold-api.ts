import { HttpClient, HttpContext } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { firstValueFrom, Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { HANDLES_OWN_MESSAGES } from '../../core/interceptors/handles-own-messages';
import { ApiResponse } from '../../core/models/api.model';

export type OldGoldPlace = 'COUNTER' | 'SAFE' | 'MISSING' | 'RETURNED';
export type OldGoldShow = 'OPEN' | 'DIFFERENCE' | 'SAFE' | 'RETURNED' | 'ALL';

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
  invoiceId: number;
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

  private async data<T>(call: Observable<ApiResponse<T>>): Promise<T> {
    return (await firstValueFrom(call)).data!;
  }

  private options() {
    return { context: new HttpContext().set(HANDLES_OWN_MESSAGES, true), timeout: TIMEOUT_MS };
  }
}
