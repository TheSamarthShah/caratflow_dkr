import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { beforeEach, describe, expect, it } from 'vitest';
import { environment } from '../../../../environments/environment';
import { HANDLES_OWN_MESSAGES } from '../../../core/interceptors/handles-own-messages';
import { PartyDataSource } from './party.data-source';

describe('PartyDataSource', () => {
  let source: PartyDataSource;
  let http: HttpTestingController;
  const url = (path: string) => `${environment.apiBaseUrl}/${path}`;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), PartyDataSource] });
    source = TestBed.inject(PartyDataSource);
    http = TestBed.inject(HttpTestingController);
  });

  it('lists with the grid query and reads the total from the pagination block', async () => {
    const query = { sort: [], filters: {}, match: 'all' as const, page: { index: 0, size: 25 } };
    const result = source.list(query);
    const req = http.expectOne(url('parties/list'));
    expect(req.request.body).toEqual(query);
    req.flush({ success: true, data: [{ id: 1 }], messages: [], pagination: { totalCount: 41 }, traceId: 't', timestamp: '' });
    expect(await result).toEqual({ rows: [{ id: 1 }], total: 41 });
  });

  it('sends a PAN only when one was typed, and never the display-only last 4', async () => {
    const saved = source.save({
      add: [{ partyCode: 'P1', pan: 'ABCDE1234F', panLast4: null }],
      update: [{ id: 2, pan: '', panLast4: '234F', rowVersion: 3 }],
      delete: [],
    });
    const req = http.expectOne(url('parties/save'));
    expect(req.request.body).toEqual({
      add: [{ partyCode: 'P1', pan: 'ABCDE1234F', panChanged: true }],
      update: [{ id: 2, pan: null, panChanged: false, rowVersion: 3 }],
      delete: [],
    });
    req.flush({ success: true, data: { insertedKeys: [7], rowVersions: { '7': 1, '2': 4 } }, messages: [], traceId: 't', timestamp: '' });
    expect(await saved).toEqual({ ok: true, messages: [], insertedKeys: [7], rowVersions: { '7': 1, '2': 4 } });
  });

  it('turns a 422 into ok:false with the server messages (INLINE ones carry their field)', async () => {
    const saved = source.save({ add: [{ partyCode: 'P1' }], update: [], delete: [] });
    const message = { code: 'PARTY_CODE_EXISTS', severity: 'ERROR', displayType: 'INLINE', text: 'Party code P1 is already used.', field: 'partyCode' };
    const req = http.expectOne(url('parties/save'));
    expect(req.request.context.get(HANDLES_OWN_MESSAGES)).toBe(true); // the summary shows them: no toast as well
    req.flush(
      { success: false, data: null, messages: [message], traceId: 't', timestamp: '' },
      { status: 422, statusText: 'Unprocessable Entity' },
    );
    expect(await saved).toEqual({ ok: false, messages: [message] });
  });
});
