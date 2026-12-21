import { Injectable, inject } from '@angular/core';
import { GridQuery } from '@cf/ui/core';
import { CfReportRejected, CfReportResult, CfReportSource } from '@cf/ui/templates';
import { firstValueFrom } from 'rxjs';
import { apiResponseOf } from '../../../core/data/api-error';
import { ApiService } from '../../../core/services/api.service';

interface RateHistoryResponse {
  rows: Record<string, unknown>[];
  totals: Record<string, string | number | null>;
}

/**
 * Rate history report (`POST /api/rates/history`). The filters are Indian calendar days ('YYYY-MM-DD');
 * the server turns them into a UTC range, so the browser never does time-zone math. Footer averages come
 * from the server, over every matching row, not just this page.
 */
@Injectable()
export class RateHistoryReportSource implements CfReportSource {
  private readonly api = inject(ApiService);

  async run(filters: Readonly<Record<string, unknown>>, query: GridQuery): Promise<CfReportResult | CfReportRejected> {
    const body = { purityId: filters['purityId'] ?? null, fromDate: filters['fromDate'] ?? null, toDate: filters['toDate'] ?? null, query };
    try {
      const res = await firstValueFrom(this.api.post<RateHistoryResponse>('rates/history', body, { ownMessages: true }));
      return { rows: res.data?.rows ?? [], total: res.pagination?.totalCount ?? 0, totals: res.data?.totals };
    } catch (error) {
      // A 422 (missing purity, range too long) goes back under the filter fields; anything else is a real failure.
      const response = apiResponseOf(error);
      if (response?.messages.length) return { ok: false, messages: response.messages };
      throw error;
    }
  }
}
