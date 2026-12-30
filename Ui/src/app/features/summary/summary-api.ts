import { HttpClient, HttpContext } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { firstValueFrom, Observable } from 'rxjs';
import { environment } from '../../../environments/environment';
import { HANDLES_OWN_MESSAGES } from '../../core/interceptors/handles-own-messages';
import { ApiResponse } from '../../core/models/api.model';

export type SummarySection = 'ATTENTION' | 'LATE' | 'DAY';

/** Where a line leads (C# SummaryLink). `from`..`to`: the days the list behind it is opened for. */
export interface SummaryLink {
  kind: 'BILL' | 'BILLS' | 'VOIDS' | 'ESTIMATES' | 'COUNT' | 'CASH_DAY' | 'CASH_DAYS' | 'SUMMARY' | 'RECEIPT' | 'OWING' | 'OLD_GOLD' | 'OLD_GOLD_BATCH' | 'OLD_GOLD_OUT'
    | 'PURCHASE' | 'PURCHASES' | 'STOCK' | 'SUPPLIER_PAYMENT' | 'SUPPLIER_PAYMENTS' | 'SUPPLIER_DUE' | 'SUPPLIER_CHEQUES'
    | 'SUPPLIER_RETURN' | 'SUPPLIER_RETURNS' | 'RETURNS_WAITING';
  from: string;
  to: string;
  id: number | null;
}

/** A text code with values the server has already formatted. */
export interface SummaryText { code: string; params: Record<string, unknown> }

/** C# SummaryLine. `list`: texts joined into the line as {{list}} ("a, b") or {{more}} (" (a, b)", or nothing). */
export interface SummaryLine extends SummaryText { section: SummarySection; link: SummaryLink; list: SummaryText[] }

export interface SummaryMessage {
  status: 'WAITING' | 'SENDING' | 'SENT' | 'GIVEN_UP' | 'UNKNOWN';
  tries: number;
  nextTryAt: string | null;
  endedAt: string | null;
  error: string | null;
  body: string;
}

/** C# SummaryDayDto. */
export interface SummaryDayData {
  day: string;
  previous: string | null;
  next: string | null;
  writtenAt: string | null;
  writtenBecause: 'CLOSED' | 'TIME' | 'LATER' | null;
  /** Not written yet: "22:30", the latest time it comes. Null with writtenAt null: this day never gets one. */
  comesAt: string | null;
  overdue: boolean;
  lateFrom: string | null;
  lateTo: string | null;
  lines: SummaryLine[];
  /** Bill id → reason, read from the bills when the page opens (never stored in the summary). */
  voidReasons: Record<string, string>;
  message: SummaryMessage | null;
  sendOn: boolean;
}

/** C# SummarySettingsDto. */
export interface SummarySettingsData {
  sendAt: string;
  discountLimit: number;
  sendOn: boolean;
  phone: string | null;
  canSend: boolean;
  rowVersion: number;
}

export interface SummarySettingsRequest {
  sendAt: string | null;
  discountLimit: string | null;
  sendOn: boolean;
  phone: string | null;
  phoneAgain: string | null;
  rowVersion: number;
}

const TIMEOUT_MS = 30_000;

/** The screens show every message themselves. The phone number only ever travels in a request body, never in an address. */
@Injectable({ providedIn: 'root' })
export class SummaryApi {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiBaseUrl}/summary`;

  /** Null: the last day that has a summary. */
  day(day: string | null): Promise<SummaryDayData> {
    return this.data(this.http.get<ApiResponse<SummaryDayData>>(`${this.url}/day${day ? `?day=${day}` : ''}`, this.options()));
  }

  settings(): Promise<SummarySettingsData> {
    return this.data(this.http.get<ApiResponse<SummarySettingsData>>(`${this.url}/settings`, this.options()));
  }

  saveSettings(body: SummarySettingsRequest): Promise<SummarySettingsData> {
    return this.data(this.http.post<ApiResponse<SummarySettingsData>>(`${this.url}/settings`, body, this.options()));
  }

  private async data<T>(call: Observable<ApiResponse<T>>): Promise<T> {
    return (await firstValueFrom(call)).data!;
  }

  private options() {
    return { context: new HttpContext().set(HANDLES_OWN_MESSAGES, true), timeout: TIMEOUT_MS };
  }
}
