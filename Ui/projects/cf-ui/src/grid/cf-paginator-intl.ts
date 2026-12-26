import { effect, inject, Injectable } from '@angular/core';
import { MatPaginatorIntl } from '@angular/material/paginator';
import { CF_TEXT_RESOLVER } from '@cf/ui/core';

/**
 * The paginator's captions through the app's texts (Material ships them in English only).
 *
 * MatPaginatorIntl is Material's hook for these captions: the paginator reads the fields below and re-renders when
 * `changes` emits. The `effect` re-reads the texts whenever the resolver's own signals change (the app's dictionary
 * when the user switches language) and tells the paginator. Provided by cf-grid, so the paginator inside it gets it.
 */
@Injectable()
export class CfPaginatorIntl extends MatPaginatorIntl {
  private readonly text = inject(CF_TEXT_RESOLVER);

  constructor() {
    super();
    // Material's English stays where the texts don't know a code (the library's default resolver echoes codes).
    const english = { ...this };
    const t = (code: string, fallback: string, params?: Record<string, unknown>) => {
      const text = this.text(code, params);
      return text === code ? fallback : text;
    };
    effect(() => {
      this.itemsPerPageLabel = t('CF_GRID_PER_PAGE', english.itemsPerPageLabel);
      this.nextPageLabel = t('CF_GRID_NEXT_PAGE', english.nextPageLabel);
      this.previousPageLabel = t('CF_GRID_PREV_PAGE', english.previousPageLabel);
      this.firstPageLabel = t('CF_GRID_FIRST_PAGE', english.firstPageLabel);
      this.lastPageLabel = t('CF_GRID_LAST_PAGE', english.lastPageLabel);
      const range = t('CF_GRID_RANGE', '{{start}} – {{end}} of {{length}}', { start: '{{start}}', end: '{{end}}', length: '{{length}}' });
      const empty = t('CF_GRID_RANGE_EMPTY', '0 of {{length}}', { length: '{{length}}' });
      // Same numbers as Material's own label; only the words come from the texts.
      this.getRangeLabel = (page, pageSize, length) => {
        if (length === 0 || pageSize === 0) return fill(empty, { length });
        length = Math.max(length, 0);
        const start = page * pageSize;
        const end = start < length ? Math.min(start + pageSize, length) : start + pageSize;
        return fill(range, { start: start + 1, end, length });
      };
      this.changes.next();
    });
  }
}

const fill = (template: string, values: Record<string, number>) =>
  template.replace(/\{\{(\w+)\}\}/g, (m, k: string) => (k in values ? String(values[k]) : m));
