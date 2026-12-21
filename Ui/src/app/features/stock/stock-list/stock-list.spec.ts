import { provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { expect, it } from 'vitest';
import { environment } from '../../../../environments/environment';
import { provideCfUi } from '../../../cf-ui.providers';
import { apiInterceptor } from '../../../core/interceptors/api.interceptor';
import { MessageService } from '../../../core/services/message.service';
import { StockList } from './stock-list';

it('says why the server refused a filter, once: here when INLINE, else in the toast', async () => {
  TestBed.configureTestingModule({
    providers: [provideHttpClient(withInterceptors([apiInterceptor])), provideHttpClientTesting(), provideCfUi(), provideRouter([])],
  });
  const http = TestBed.inject(HttpTestingController);
  const fixture = TestBed.createComponent(StockList);
  const banner = () => (fixture.nativeElement as HTMLElement).querySelector('[data-cf-field="listError"]')?.textContent;
  const refuse = async (displayType: string) => {
    fixture.componentInstance.query.update((q) => ({ ...q }));
    fixture.detectChanges();
    for (const call of http.match(`${environment.apiBaseUrl}/stock/tags/list`)) {
      if (!call.cancelled) call.flush({ success: false, data: null, traceId: 'T', timestamp: '', messages: [
        { code: 'VALIDATION_ERROR', field: 'filters.grossWt', text: 'Not valid', severity: 'ERROR', displayType },
      ] }, { status: 422, statusText: 'Refused' });
    }
    await new Promise((r) => setTimeout(r)); // the screen's `await` on the call
    await fixture.whenStable();
  };
  await refuse('INLINE');
  expect(banner()).toContain('TAG_GROSS_WT: Not valid');
  expect(TestBed.inject(MessageService).toasts()).toEqual([]);
  await refuse('TOAST');
  expect(banner()).toBeUndefined();
  expect(TestBed.inject(MessageService).toasts()).toHaveLength(1);
});
