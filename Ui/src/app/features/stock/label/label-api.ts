import { HttpClient, HttpContext } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { GridQuery } from '@cf/ui/core';
import { firstValueFrom, Observable } from 'rxjs';
import { environment } from '../../../../environments/environment';
import { HANDLES_OWN_MESSAGES } from '../../../core/interceptors/handles-own-messages';
import { ApiResponse } from '../../../core/models/api.model';
import { LabelFormat, TagLabel } from './label-layout';

/** `printedBefore`: how many labels the person was told about; another number on the server prints nothing. */
export interface LabelItem { tagId: number; printedBefore: number }

/** C# TagLabelCheck. */
export interface LabelCheck {
  /** In stock, no label yet. */
  without: number;
  /** In stock, has a label already. */
  with: number;
  notInStock: number;
  max: number;
  /** By tag number, whatever the list is sorted by. */
  items: LabelItem[];
  /** Of `items`; null without any. */
  firstTagNo: string | null;
  lastTagNo: string | null;
}

/** C# TagLabelPrintResponse. */
export interface LabelPrintAnswer {
  labels: TagLabel[];
  format: LabelFormat;
  shopName: string;
  printedAt: string;
  printedBy: string;
}

/** One stored print on the tag page (C# TagLabelCopy), newest first. */
export interface LabelCopy { copyNo: number; printedAt: string; printedBy: string }

/** C# TagLabelSettingsDto. */
export interface LabelSettings { format: LabelFormat; shopName: string | null; branchName: string; presets: LabelFormat[]; rowVersion: number }

const TIMEOUT_MS = 30_000;

/** Tag labels (D26). The screens show every message themselves. */
@Injectable({ providedIn: 'root' })
export class LabelApi {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiBaseUrl}/stock/labels`;

  check(query: GridQuery, reprints: boolean): Promise<LabelCheck> {
    return this.data(this.http.post<ApiResponse<LabelCheck>>(`${this.url}/check`, { query, reprints }, this.options()));
  }

  /** NOT safe to send again by itself: every answer counts as printed, also one that gets lost on the way. */
  print(items: readonly LabelItem[]): Promise<LabelPrintAnswer> {
    return this.data(this.http.post<ApiResponse<LabelPrintAnswer>>(`${this.url}/print`, { items }, this.options()));
  }

  /** How often a piece's label was printed, as of now. */
  async copies(tagId: number): Promise<LabelCopy[]> {
    const tag = await this.data(this.http.get<ApiResponse<{ labels?: LabelCopy[] }>>(`${environment.apiBaseUrl}/stock/tags/${tagId}`, this.options()));
    return tag.labels ?? [];
  }

  settings(): Promise<LabelSettings> {
    return this.data(this.http.get<ApiResponse<LabelSettings>>(`${this.url}/settings`, this.options()));
  }

  saveSettings(body: { format: LabelFormat; shopName: string | null; rowVersion: number }): Promise<LabelSettings> {
    return this.data(this.http.post<ApiResponse<LabelSettings>>(`${this.url}/settings`, body, this.options()));
  }

  private async data<T>(call: Observable<ApiResponse<T>>): Promise<T> {
    return (await firstValueFrom(call)).data!;
  }

  private options() {
    return { context: new HttpContext().set(HANDLES_OWN_MESSAGES, true), timeout: TIMEOUT_MS };
  }
}
