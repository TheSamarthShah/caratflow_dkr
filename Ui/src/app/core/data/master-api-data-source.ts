import { ErrorHandler, inject } from '@angular/core';
import { CfDataSource, GridQuery, SaveObj, SaveOutcome } from '@cf/ui/core';
import { firstValueFrom } from 'rxjs';
import { ApiService } from '../services/api.service';
import { apiResponseOf } from './api-error';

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
 * A slice subclasses it to reshape a row on its way to the server (`toServer`) or to follow up a save (`afterSave`).
 */
export abstract class MasterApiDataSource implements CfDataSource<Row> {
  protected readonly api = inject(ApiService);
  private readonly errors = inject(ErrorHandler);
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

  /** A failed list / get: the server's words (e.g. 403 PERMISSION_DENIED "your role does not allow this"). */
  describeError(error: unknown): string | null {
    const texts = (apiResponseOf(error)?.messages ?? []).map((m) => m.text).filter(Boolean);
    return texts.length ? texts.join(' ') : null;
  }

  /**
   * After a successful save, before the screen moves on (the save stays "busy" until this resolves). For a
   * slice whose answer carries more than the master fields, e.g. the users' first password. Default: nothing.
   */
  protected async afterSave(_data: Row | undefined, _changes: SaveObj<Row>): Promise<void> {
    // nothing by default
  }

  async save(changes: SaveObj<Row>): Promise<SaveOutcome> {
    const body: SaveObj<Row> = {
      add: changes.add.map((r) => this.toServer(r)),
      update: changes.update.map((r) => this.toServer(r)),
      delete: changes.delete.map((r) => this.toServer(r)),
    };
    let data: MasterSaveResponse | undefined;
    try {
      const res = await firstValueFrom(this.api.post<MasterSaveResponse>(`${this.endpoint}/save`, body, { ownMessages: true }));
      data = res.data ?? undefined;
    } catch (error) {
      // The interceptor turns every HTTP failure (422 validation, 409 conflict, offline) into an ApiResponse.
      // All its messages go back: INLINE ones land under their field, the rest in the screen's error summary
      // (`ownMessages`: not in a toast or dialog as well).
      const response = apiResponseOf(error);
      if (response?.messages.length) return { ok: false, messages: response.messages };
      throw error;
    }
    // Saved. A failure in the follow-up must not turn that into "not saved" (a retry would add the row twice).
    try {
      await this.afterSave(data as Row | undefined, changes);
    } catch (error) {
      this.errors.handleError(error);
    }
    return { ok: true, messages: [], insertedKeys: data?.insertedKeys, rowVersions: data?.rowVersions };
  }
}

