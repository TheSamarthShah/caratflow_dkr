import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { CF_TEXT_RESOLVER } from '@cf/ui/core';
import { describe, expect, it } from 'vitest';
import { CfPaginatorIntl } from './cf-paginator-intl';

/** A resolver that reads a signal, like the app's dictionary: switching the language re-reads every caption. */
function setup(texts: Record<string, string>) {
  const dict = signal(texts);
  TestBed.configureTestingModule({
    providers: [
      CfPaginatorIntl,
      {
        provide: CF_TEXT_RESOLVER,
        useValue: (code: string, params?: Record<string, unknown>) =>
          (dict()[code] ?? code).replace(/\{\{(\w+)\}\}/g, (m, k: string) => (params && k in params ? String(params[k]) : m)),
      },
    ],
  });
  const intl = TestBed.inject(CfPaginatorIntl);
  TestBed.tick(); // runs the effect
  return { intl, dict };
}

describe('CfPaginatorIntl', () => {
  it('takes the captions and the range from the texts and follows a change of language', () => {
    const { intl, dict } = setup({ CF_GRID_PER_PAGE: 'हर पेज पर:', CF_GRID_RANGE: '{{length}} में से {{start}} – {{end}}', CF_GRID_RANGE_EMPTY: '{{length}} में से 0' });
    let changes = 0;
    intl.changes.subscribe(() => changes++);
    expect(intl.itemsPerPageLabel).toBe('हर पेज पर:');
    expect(intl.getRangeLabel(1, 50, 120)).toBe('120 में से 51 – 100');
    expect(intl.getRangeLabel(0, 50, 0)).toBe('0 में से 0');

    dict.set({ CF_GRID_PER_PAGE: 'દરેક પેજ પર:' });
    TestBed.tick();
    expect(intl.itemsPerPageLabel).toBe('દરેક પેજ પર:');
    expect(changes).toBe(1); // the paginator is told to re-render
  });

  it("keeps Material's English where the texts don't know a code", () => {
    const { intl } = setup({});
    expect(intl.itemsPerPageLabel).toBe('Items per page:');
    expect(intl.nextPageLabel).toBe('Next page');
    expect(intl.getRangeLabel(0, 10, 25)).toBe('1 – 10 of 25');
    expect(intl.getRangeLabel(0, 10, 0)).toBe('0 of 0');
  });
});
