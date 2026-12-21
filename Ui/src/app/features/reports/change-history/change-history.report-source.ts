import { Injectable, inject } from '@angular/core';
import { GridQuery } from '@cf/ui/core';
import { CfReportRejected, CfReportResult, CfReportSource } from '@cf/ui/templates';
import { firstValueFrom } from 'rxjs';
import { apiResponseOf } from '../../../core/data/api-error';
import { ApiService } from '../../../core/services/api.service';
import { MessageService } from '../../../core/services/message.service';

/**
 * Audit times are shown in IST whatever the browser's time zone (AGENTS.md "Dates and times"), with seconds:
 * two changes a few seconds apart must read apart. Intl.DateTimeFormat with an explicit timeZone does the
 * conversion; no hand-written offset math.
 */
const IST = new Intl.DateTimeFormat('en-IN', {
  timeZone: 'Asia/Kolkata',
  day: '2-digit', month: '2-digit', year: 'numeric',
  hour: '2-digit', minute: '2-digit', second: '2-digit', hourCycle: 'h23',
});

/** ISO instant → 'dd/MM/yyyy HH:mm:ss' IST. formatToParts gives named pieces, so the order is ours, not the locale's. */
export function formatIst(iso: unknown): string {
  if (typeof iso !== 'string' || iso === '') return '';
  const parts = Object.fromEntries(IST.formatToParts(new Date(iso)).map((p) => [p.type, p.value]));
  return `${parts['day']}/${parts['month']}/${parts['year']} ${parts['hour']}:${parts['minute']}:${parts['second']}`;
}

/**
 * Change history report (`POST /api/audit/history`, D15). Filters are Indian calendar days ('YYYY-MM-DD'); the
 * server turns them into a UTC range. A change with no app user (CLI, raw SQL) shows as "System".
 */
@Injectable()
export class ChangeHistoryReportSource implements CfReportSource {
  private readonly api = inject(ApiService);
  private readonly messages = inject(MessageService);

  async run(filters: Readonly<Record<string, unknown>>, query: GridQuery): Promise<CfReportResult | CfReportRejected> {
    const body = {
      tableName: filters['tableName'] ?? null,
      rowKey: filters['rowKey'] ?? null,
      userId: filters['userId'] ?? null,
      fromDate: filters['fromDate'] ?? null,
      toDate: filters['toDate'] ?? null,
      query,
    };
    try {
      const res = await firstValueFrom(this.api.post<Record<string, unknown>[]>('audit/history', body, { ownMessages: true }));
      const system = this.messages.resolve('AUDIT_SYSTEM_USER').text;
      const rows = (res.data ?? []).map((row) => ({
        ...row,
        changedAt: formatIst(row['changedAt']),
        userName: row['userName'] ?? row['userId'] ?? system,
      }));
      return { rows, total: res.pagination?.totalCount ?? 0 };
    } catch (error) {
      // A 422 (unknown table, range too long) goes back under the filter fields; anything else is a real failure.
      const response = apiResponseOf(error);
      if (response?.messages.length) return { ok: false, messages: response.messages };
      throw error;
    }
  }
}
