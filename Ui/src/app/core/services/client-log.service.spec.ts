import { HttpClient, HttpContext, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';
import { afterEach, beforeEach, expect, it, vi } from 'vitest';
import { environment } from '../../../environments/environment';
import { apiInterceptor } from '../interceptors/api.interceptor';
import { HANDLES_OWN_MESSAGES } from '../interceptors/handles-own-messages';
import { ApiMessage } from '../models/api.model';
import { ClientLogService } from './client-log.service';
import { MessageService } from './message.service';

const LOG = `${environment.apiBaseUrl}/common/client-log`;
const nativeError = console.error;
let http: HttpTestingController;
let log: ClientLogService;
let messages: MessageService;

beforeEach(() => {
  console.error = vi.fn(); // ClientLogService keeps and calls the one it finds
  TestBed.configureTestingModule({ providers: [provideHttpClient(withInterceptors([apiInterceptor])), provideHttpClientTesting()] });
  http = TestBed.inject(HttpTestingController);
  log = TestBed.inject(ClientLogService);
  messages = TestBed.inject(MessageService);
});
afterEach(() => {
  console.error = nativeError;
  http.verify();
});

/** A call that fails, as its caller catches it: with this message, or without any answer. */
async function failed(displayType: ApiMessage['displayType'] | null, own = false): Promise<unknown> {
  const call = firstValueFrom(TestBed.inject(HttpClient).get('/api/x', { context: new HttpContext().set(HANDLES_OWN_MESSAGES, own) }))
    .catch((e: unknown) => e);
  const request = http.expectOne('/api/x');
  if (displayType === null) request.error(new ProgressEvent('error'));
  else request.flush({ success: false, data: null, traceId: 'T1', timestamp: '', messages: [{ code: 'X', text: 'X', severity: 'ERROR', displayType }] },
    { status: 422, statusText: 'Refused' });
  return call;
}
const applicationError = () => messages.activeDialog()?.code === 'CLIENT_ERROR';

it.each(['TOAST', 'DIALOG'] as const)('a %s the user has seen: no second dialog, and nothing to log (the server did)', async (type) => {
  log.logError(await failed(type));
  http.expectNone(LOG);
  expect(applicationError()).toBe(false);
  messages.closeDialog();
  expect(messages.activeDialog()).toBeNull();
});

it('an INLINE message nobody displayed: the dialog comes, with a reference that is in the log', async () => {
  log.logError(await failed('INLINE'));
  const { clientTraceId, message } = http.expectOne(LOG).request.body as { clientTraceId: string; message: string };
  expect(message).toContain('T1');
  expect(applicationError()).toBe(true);
  expect(messages.activeDialog()!.text).toContain(clientTraceId);
});

it('a call that shows its own messages was not displayed globally: the dialog comes', async () => {
  log.logError(await failed('TOAST', true));
  http.expectOne(LOG);
  expect(applicationError()).toBe(true);
});

it('no answer from the server: the connection dialog is enough for the user, but it is logged', async () => {
  log.logError(await failed(null));
  expect(http.expectOne(LOG).request.body).toMatchObject({ message: expect.stringContaining('NETWORK_ERROR') });
  expect(messages.activeDialog()?.code).toBe('NETWORK_ERROR');
  messages.closeDialog();
  expect(messages.activeDialog()).toBeNull();
});

it('only that exact failure counts as seen: a copy with the same content does not', async () => {
  const seen = (await failed('TOAST')) as object;
  log.logError({ ...seen });
  http.expectOne(LOG);
  expect(applicationError()).toBe(true);
});

it('what is sent: the page without its query, no user agent, no contents of objects, short fields', () => {
  history.replaceState(null, '', '/sales/bill?customer=Ravi#x');
  console.error('save failed', { name: 'Ravi Kumar', phone: '9876543210' }, new Error('x'.repeat(5000)));
  const body = http.expectOne(LOG).request.body as Record<string, string | undefined>;
  expect(body['url']).toBe(`${location.origin}/sales/bill`);
  expect(body['userAgent']).toBeUndefined();
  expect(body['message']).not.toContain('Ravi');
  expect(body['message']).not.toContain('9876543210');
  expect(body['message']).toContain('[Object]');
  expect(body['message']!.length).toBeLessThanOrEqual(1000);
  expect(body['stackTrace']!.length).toBeLessThanOrEqual(4000);
  history.replaceState(null, '', '/');
});
