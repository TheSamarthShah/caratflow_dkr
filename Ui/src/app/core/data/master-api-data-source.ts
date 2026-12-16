import { HttpErrorResponse } from '@angular/common/http';
import { inject } from '@angular/core';
import { CfDataSource, GridQuery, SaveObj, SaveOutcome } from '@cf/ui/core';
import { firstValueFrom } from 'rxjs';
import { ApiResponse } from '../models/api.model';
import { ApiService } from '../services/api.service';

type Row = Record<string, unknown>;

/** The master save answer (C# MasterSaveResponse). */
interface MasterSaveResponse {
  insertedKeys: unknown[];
  rowVersions: Record<string, number>;
}

/**
 * CfDataSource for a master slice with the standard endpoints:
 *   POST {endpoint}/list  (GridQuery → rows + pagination)   GET {endpoint}/{id}   POST {endpoint}/save
 * The JSON master template calls it; cf-form / cf-grid never do (components never call APIs).
 * A slice subclasses it only to reshape a row on its way to the server (`toServer`).
 */
export abstract class MasterApiDataSource implements CfDataSource<Row> {
  protected readonly api = inject(ApiService);
  protected abstract readonly endpoint: string;

  /** Reshape one row before saving (e.g. send a write-only field only when it changed). Default: as is. */
  protected toServer(row: Row): Row {
    return row;
  }

  async list(query: GridQuery): Promise<{ rows: Row[]; total: number }> {
    // firstValueFrom: HttpClient's Observable completes after one answer, so a Promise fits the template's async code.
    const res = await firstValueFrom(this.api.post<Row[]>(`${this.endpoint}/list`, query));
    return { rows: res.data ?? [], total: res.pagination?.totalCount ?? 0 };
  }

  async get(key: unknown): Promise<Row> {
    const res = await firstValueFrom(this.api.get<Row>(`${this.endpoint}/${encodeURIComponent(String(key))}`));
    return res.data ?? {};
  }

  async save(changes: SaveObj<Row>): Promise<SaveOutcome> {
    const body: SaveObj<Row> = {
      add: changes.add.map((r) => this.toServer(r)),
      update: changes.update.map((r) => this.toServer(r)),
      delete: changes.delete.map((r) => this.toServer(r)),
    };
    try {
      const res = await firstValueFrom(this.api.post<MasterSaveResponse>(`${this.endpoint}/save`, body));
      return { ok: true, messages: [], insertedKeys: res.data?.insertedKeys, rowVersions: res.data?.rowVersions };
    } catch (error) {
      // The interceptor turns every HTTP failure (422 validation, 409 conflict, offline) into an ApiResponse.
      // All its messages go back: INLINE ones land under their field, the rest in the screen's error summary.
      const response = apiResponseOf(error);
      if (response) return { ok: false, messages: response.messages };
      throw error;
    }
  }
}

/** The envelope, whether the interceptor already unwrapped it or it still sits in an HttpErrorResponse. */
function apiResponseOf(error: unknown): ApiResponse<unknown> | null {
  if (isApiResponse(error)) return error;
  if (error instanceof HttpErrorResponse && isApiResponse(error.error)) return error.error;
  return null;
}

function isApiResponse(value: unknown): value is ApiResponse<unknown> {
  return typeof value === 'object' && value !== null && Array.isArray((value as ApiResponse<unknown>).messages);
}
