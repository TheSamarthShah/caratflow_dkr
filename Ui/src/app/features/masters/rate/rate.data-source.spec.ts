import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { beforeEach, describe, expect, it } from 'vitest';
import { environment } from '../../../../environments/environment';
import { RateHistoryReportSource } from '../../reports/rate-history/rate-history.report-source';
import { RateDataSource } from './rate.data-source';

const url = (path: string) => `${environment.apiBaseUrl}/${path}`;
const envelope = (data: unknown, extra: object = {}) => ({ success: true, data, messages: [], traceId: 't', timestamp: '', ...extra });

describe('RateDataSource', () => {
  let http: HttpTestingController;
  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), RateDataSource] });
    http = TestBed.inject(HttpTestingController);
  });

  it('sends only the five input fields; a blank effectiveFrom means "now" on the server', async () => {
    const saved = TestBed.inject(RateDataSource).save({
      add: [{ purityId: 2, purityCode: 'AU916', purityName: '22K', sellRatePerGram: '6500.5000', buyRatePerGram: '6400', effectiveFrom: '', allBranches: undefined, branchName: null }],
      update: [],
      delete: [],
    });
    const req = http.expectOne(url('rates/save'));
    expect(req.request.body.add).toEqual([
      { purityId: 2, sellRatePerGram: '6500.5000', buyRatePerGram: '6400', effectiveFrom: null, allBranches: false },
    ]);
    req.flush(envelope({ insertedKeys: [9], rowVersions: { '9': 1 } }));
    expect(await saved).toMatchObject({ ok: true, insertedKeys: [9] });
  });
});

describe('RateHistoryReportSource', () => {
  let http: HttpTestingController;
  const query = { sort: [], filters: {}, match: 'all' as const, page: { index: 0, size: 50 } };
  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), RateHistoryReportSource] });
    http = TestBed.inject(HttpTestingController);
  });

  it('posts the filters with the grid query and returns rows, total and server totals', async () => {
    const result = TestBed.inject(RateHistoryReportSource).run({ purityId: 2, fromDate: '2026-12-01', toDate: null, purityName: '22K' }, query);
    const req = http.expectOne(url('rates/history'));
    expect(req.request.body).toEqual({ purityId: 2, fromDate: '2026-12-01', toDate: null, query });
    req.flush(envelope({ rows: [{ id: 1 }], totals: { sellRatePerGram: '6500.2500' } }, { pagination: { totalCount: 12 } }));
    expect(await result).toEqual({ rows: [{ id: 1 }], total: 12, totals: { sellRatePerGram: '6500.2500' } });
  });

  it('turns a 422 into a rejected run carrying the server messages', async () => {
    const result = TestBed.inject(RateHistoryReportSource).run({}, query);
    const message = { code: 'FIELD_REQUIRED', severity: 'ERROR', displayType: 'INLINE', text: 'This field is required.', field: 'purityId' };
    http.expectOne(url('rates/history')).flush(
      { success: false, data: null, messages: [message], traceId: 't', timestamp: '' },
      { status: 422, statusText: 'Unprocessable Entity' },
    );
    expect(await result).toEqual({ ok: false, messages: [message] });
  });
});
