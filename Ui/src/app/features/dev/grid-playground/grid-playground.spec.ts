import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { expect, it, vi } from 'vitest';
import { provideCfUi } from '../../../cf-ui.providers';
import { GridPlayground } from './grid-playground';

it('renders both lists and cancels an obsolete server page during the delay', () => {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting(), provideCfUi()] });
  const fixture = TestBed.createComponent(GridPlayground);
  const screen = fixture.componentInstance;
  vi.useFakeTimers();
  try {
    fixture.detectChanges();
    const [client, server] = (fixture.nativeElement as HTMLElement).querySelectorAll('cf-grid');
    expect(client.querySelectorAll('tbody tr')).toHaveLength(25);
    expect(client.querySelector('tbody [data-cf-field="partyId"]')?.textContent).toContain('Supplier 1');
    expect(client.querySelector('tfoot [data-cf-field="purity"]')?.textContent).toMatch(/\d+\.\d{2}/);
    expect(server.querySelector('mat-progress-bar')).toBeTruthy();
    vi.advanceTimersByTime(200);
    screen.query.update(q => ({ ...q, page: { index: 799, size: 25 } }));
    fixture.detectChanges();
    vi.advanceTimersByTime(100);
    expect(screen.result().rows).toHaveLength(0);
    vi.advanceTimersByTime(200);
    fixture.detectChanges();
    expect(screen.result().total).toBe(20000);
    expect(server.querySelector('tbody tr:last-child [data-cf-field="tagNo"]')?.textContent).toContain('T20000');
    expect(server.querySelector('mat-progress-bar')).toBeNull();
    expect(server.querySelector('tfoot')?.textContent).toBeFalsy();
  } finally {
    vi.useRealTimers();
  }
});
