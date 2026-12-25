import { HttpClient, HttpContext, HttpHeaders } from '@angular/common/http';
import { inject, Injectable } from '@angular/core';
import { GridQuery } from '@cf/ui/core';
import { firstValueFrom, Observable } from 'rxjs';
import { environment } from '../../../../environments/environment';
import { HANDLES_OWN_MESSAGES } from '../../../core/interceptors/handles-own-messages';
import { ApiResponse } from '../../../core/models/api.model';

export interface ImportCode { code: string; name: string; metalType: string | null }
/** C# StockImportSetup. `columns` is the only list of columns: the template is made from it. */
export interface ImportSetup {
  columns: readonly string[];
  required: readonly string[];
  maxBytes: number;
  maxRows: number;
  categories: readonly ImportCode[];
  purities: readonly ImportCode[];
  stoneTypes: readonly ImportCode[];
}

/** `row` as Excel counts; null = the whole file. `text` comes ready from the server. */
export interface ImportProblem { row: number | null; column: string | null; value: string | null; code: string; text: string }
export interface ImportWarning { code: string; text: string; important: boolean }
export interface ImportTotal { purityCode: string; metalType: string; pieces: number; grossWt: number; netWt: number; fineWt: number }

/** C# StockImportCheck. `fingerprint` only when nothing stands in the way; the import sends it back. */
export interface ImportCheck {
  rows: number;
  emptyRows: number;
  badRows: number;
  problemCount: number;
  problems: readonly ImportProblem[];
  warnings: readonly ImportWarning[];
  byPurity: readonly ImportTotal[];
  numbers: readonly { prefix: string; next: string }[];
  oldestDate: string | null;
  newestDate: string | null;
  fingerprint: string | null;
}

export interface ImportResult { id: number; pieces: number; byPurity: readonly ImportTotal[]; alreadyDone: boolean }
export interface ImportListItem { id: number; fileName: string; pieces: number; createdAt: string; createdBy: string }
/** The weights of the import, the status of now. `tagId` null: the piece is in another branch. */
export interface ImportPiece {
  tagId: number | null;
  tagNo: string;
  categoryName: string;
  purityCode: string;
  grossWt: number;
  netWt: number;
  fineWt: number;
  status: string;
}
export interface Page<T> { rows: T[]; total: number }

const TIMEOUT_MS = 30_000;
/** Reading 10,000 rows and writing them. NGINX gives up after 60 s; both ends then say "no answer", and asking again is safe. */
const FILE_TIMEOUT_MS = 120_000;

/** Stock import (D25). The screens show every message themselves. */
@Injectable({ providedIn: 'root' })
export class ImportApi {
  private readonly http = inject(HttpClient);
  private readonly url = `${environment.apiBaseUrl}/stock/import`;

  setup(): Promise<ImportSetup> {
    return this.data(this.http.get<ApiResponse<ImportSetup>>(`${this.url}/setup`, this.options()));
  }

  /** Writes nothing. */
  check(bytes: ArrayBuffer): Promise<ImportCheck> {
    return this.data(this.http.post<ApiResponse<ImportCheck>>(`${this.url}/check`, bytes, this.fileOptions()));
  }

  /** Safe to send again with the same key: it answers what was stored. */
  import(bytes: ArrayBuffer, key: string, fingerprint: string, fileName: string): Promise<ImportResult> {
    return this.data(this.http.post<ApiResponse<ImportResult>>(this.url, bytes, { ...this.fileOptions(), params: { key, fingerprint, fileName } }));
  }

  list(query: GridQuery): Promise<Page<ImportListItem>> {
    return this.page(this.http.post<ApiResponse<ImportListItem[]>>(`${this.url}/list`, { sort: query.sort, page: query.page }, this.options()));
  }

  pieces(id: number, query: GridQuery): Promise<Page<ImportPiece>> {
    return this.page(this.http.post<ApiResponse<ImportPiece[]>>(`${this.url}/${id}/pieces`, { sort: query.sort, page: query.page }, this.options()));
  }

  private async data<T>(call: Observable<ApiResponse<T>>): Promise<T> {
    return (await firstValueFrom(call)).data!;
  }

  private async page<T>(call: Observable<ApiResponse<T[]>>): Promise<Page<T>> {
    const res = await firstValueFrom(call);
    return { rows: res.data ?? [], total: res.pagination?.totalCount ?? 0 };
  }

  private options(timeout = TIMEOUT_MS) {
    return { context: new HttpContext().set(HANDLES_OWN_MESSAGES, true), timeout };
  }

  /** The bytes as they are: the server decides what they mean, and gets the same ones twice. */
  private fileOptions() {
    return { ...this.options(FILE_TIMEOUT_MS), headers: new HttpHeaders({ 'Content-Type': 'text/csv' }) };
  }
}
