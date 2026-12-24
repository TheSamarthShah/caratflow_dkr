import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { ComponentFixture, TestBed } from '@angular/core/testing';
import { provideRouter, Router } from '@angular/router';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { environment } from '../../../../environments/environment';
import { provideCfUi } from '../../../cf-ui.providers';
import { SessionService } from '../../../core/auth/session.service';
import { EstimateRow, Estimates } from './estimates';

const jwt = `h.${btoa(JSON.stringify({ cid: '1', uid: 'u', bid: '1' })).replace(/=+$/, '')}.s`;
const ROW: EstimateRow = {
  id: 7, estimateNo: 'MAIN/E2627/000007', estimateDate: '2026-12-23', validUntil: '2026-12-23', custName: null, custPhone: null, netPayable: 1000,
  status: 'EXPIRED', pieces: 3, piecesBilled: 1, billNos: null, removedTags: 'R9', createdBy: 'Cashier',
};
let http: HttpTestingController;

beforeEach(() => {
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]),
      { provide: SessionService, useValue: { accessToken: signal(jwt), can: () => true } },
    ],
  });
  http = TestBed.inject(HttpTestingController);
  vi.spyOn(TestBed.inject(Router), 'navigate').mockResolvedValue(true);
});

async function settle(fixture: ComponentFixture<Estimates>) {
  fixture.detectChanges();
  await new Promise((r) => setTimeout(r));
}
async function answer(fixture: ComponentFixture<Estimates>) {
  await settle(fixture);
  const [call] = http.match(`${environment.apiBaseUrl}/sales/estimates/list`).filter((r) => !r.cancelled);
  call.flush({
    success: true, traceId: 'T', timestamp: '', messages: [], data: { rows: [ROW], from: '2026-12-23', to: '2026-12-23', allDates: false },
    pagination: { totalCount: 1, pageIndex: 0, pageSize: 50 },
  });
  await settle(fixture);
  return call.request.body as Record<string, unknown>;
}

describe('Estimates', () => {
  it('lists today first; the owner finds pieces never billed and removed from stock', async () => {
    const fixture = TestBed.createComponent(Estimates);
    const list = fixture.componentInstance;
    expect(await answer(fixture)).toEqual({ sort: [], page: { index: 0, size: 50 } });
    expect(list.range()).toBe('23/12/2026');
    expect(list.rows()[0]).toMatchObject({ billed: 'ESTIMATES_N_OF_M', note: 'ESTIMATES_REMOVED' });

    list.form().set({ neverBilled: true });
    await list.search();
    expect(await answer(fixture)).toMatchObject({ neverBilled: true });
  });

  it('offers no column filters: the server takes only the form above the list', async () => {
    const fixture = TestBed.createComponent(Estimates);
    await answer(fixture);
    const grid = (fixture.nativeElement as HTMLElement).querySelector('cf-grid')!;
    expect(grid.querySelectorAll('th').length).toBeGreaterThan(0);
    expect(grid.querySelector('[data-cf-action="filter"]')).toBeNull();
  });

  it('opens an estimate, and comes back to the same filters', async () => {
    const first = TestBed.createComponent(Estimates);
    await answer(first);
    first.componentInstance.form().set({ customer: 'Ravi' });
    await first.componentInstance.search();
    await answer(first);
    first.componentInstance.open({ id: 7 });
    expect(TestBed.inject(Router).navigate).toHaveBeenCalledWith(['/sales/estimate', 7]);
    first.destroy();
    expect(await answer(TestBed.createComponent(Estimates))).toMatchObject({ customer: 'Ravi' });
  });
});
