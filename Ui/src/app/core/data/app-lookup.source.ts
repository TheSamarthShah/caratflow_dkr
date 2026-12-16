import { inject, Injectable } from '@angular/core';
import { CfLookupQuery, CfLookupResult, CfLookupSource } from '@cf/ui/core';
import { firstValueFrom } from 'rxjs';
import { ApiService } from '../services/api.service';

/**
 * CaratFlow's one lookup source (docs/cf-ui-design.md §6b): every lookup field searches through
 * `POST /api/lookup/{id}`. The id is a server-registered name ('party.customer'); this class never
 * sends a table, column or SQL, so the server alone decides what a lookup may return.
 */
@Injectable({ providedIn: 'root' })
export class AppLookupSource implements CfLookupSource {
  private readonly api = inject(ApiService);

  async search(id: string, query: CfLookupQuery): Promise<CfLookupResult> {
    const res = await firstValueFrom(this.api.post<CfLookupResult>(`lookup/${encodeURIComponent(id)}`, query));
    return res.data ?? { rows: [], total: 0, columns: [] };
  }

  async resolve(id: string, values: unknown[], params?: Record<string, unknown>): Promise<Record<string, unknown>[]> {
    if (values.length === 0) return [];
    const res = await firstValueFrom(
      this.api.post<Record<string, unknown>[]>(`lookup/${encodeURIComponent(id)}/resolve`, { values, params }),
    );
    return res.data ?? [];
  }
}
