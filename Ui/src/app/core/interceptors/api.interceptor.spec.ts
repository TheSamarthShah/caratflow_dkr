import { HttpClient, HttpContext, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { environment } from '../../../environments/environment';
import { SessionService } from '../auth/session.service';
import { MessageService } from '../services/message.service';
import { apiInterceptor } from './api.interceptor';
import { HANDLES_OWN_MESSAGES } from './handles-own-messages';

const base = environment.apiBaseUrl;
const ok = <T>(data: T) => ({ success: true, messages: [], traceId: 't', timestamp: '', data });
const unauthorized = { status: 401, statusText: 'Unauthorized' };

describe('apiInterceptor', () => {
  let http: HttpTestingController;
  let client: HttpClient;
  let session: SessionService;

  beforeEach(async () => {
    localStorage.clear();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(withInterceptors([apiInterceptor])),
        provideHttpClientTesting(),
        { provide: MessageService, useValue: { currentLang: () => 'en', dispatchMany: vi.fn(), resolve: (code: string) => ({ code, severity: 'ERROR', displayType: 'INLINE', text: `text of ${code}` }) } },
      ],
    });
    http = TestBed.inject(HttpTestingController);
    client = TestBed.inject(HttpClient);
    session = TestBed.inject(SessionService);

    const signIn = session.signIn('DEV', 'u', 'p');
    http.expectOne(`${base}/auth/login`).flush(ok({
      accessToken: 'old', expiresAt: new Date(Date.now() + 60_000).toISOString(),
      clientCode: 'DEV', userId: 'u', fullName: 'U', branchId: 1, branchName: 'Main', role: 'CASHIER', permissions: [],
    }));
    await signIn;
  });
  afterEach(() => {
    http.verify();
    localStorage.clear();
  });

  const refreshWith = (accessToken: string) => http.expectOne(`${base}/auth/refresh`).flush(ok({
    accessToken, expiresAt: new Date(Date.now() + 30 * 60_000).toISOString(),
    clientCode: 'DEV', userId: 'u', fullName: 'U', branchId: 1, branchName: 'Main', role: 'CASHIER', permissions: [],
  }));
  const settle = () => new Promise((r) => setTimeout(r));

  it('an expired token on a save: refreshes, then sends the SAME request again with the new token', async () => {
    const save = firstValueFrom(client.post(`${base}/parties/save`, { add: [{ name: 'X' }] }));

    const first = http.expectOne(`${base}/parties/save`);
    expect(first.request.headers.get('Authorization')).toBe('Bearer old');
    first.flush({ success: false, messages: [] }, unauthorized);
    await settle();

    refreshWith('new');
    await settle();

    const retry = http.expectOne(`${base}/parties/save`);
    expect(retry.request.headers.get('Authorization')).toBe('Bearer new');
    expect(retry.request.body).toEqual({ add: [{ name: 'X' }] }); // the form's data, unchanged
    retry.flush(ok({ insertedKeys: [7] }));

    expect(await save).toMatchObject({ data: { insertedKeys: [7] } });
  });

  it('several calls failing at once share one refresh', async () => {
    const a = firstValueFrom(client.get(`${base}/a`));
    const b = firstValueFrom(client.get(`${base}/b`));
    http.expectOne(`${base}/a`).flush(null, unauthorized);
    http.expectOne(`${base}/b`).flush(null, unauthorized);
    await settle();

    refreshWith('new'); // expectOne: exactly one refresh request
    await settle();
    http.expectOne(`${base}/a`).flush(ok(1));
    http.expectOne(`${base}/b`).flush(ok(2));
    expect([(await a as { data: number }).data, (await b as { data: number }).data]).toEqual([1, 2]);
  });

  it('HANDLES_OWN_MESSAGES: no global toast or dialog, but the token and the 401 refresh stay, and the status is known', async () => {
    const dispatch = vi.mocked(TestBed.inject(MessageService).dispatchMany);
    const send = (own: boolean) => firstValueFrom(client.post(`${base}/bill`, {}, {
      context: new HttpContext().set(HANDLES_OWN_MESSAGES, own),
    })).catch((e: unknown) => e);
    const failed = { success: false, data: null, traceId: 't', timestamp: '', messages: [{ code: 'INTERNAL_ERROR' }] };

    const own = send(true);
    const first = http.expectOne(`${base}/bill`);
    expect(first.request.headers.get('Authorization')).toBe('Bearer old');
    first.flush(null, unauthorized);
    await settle();
    refreshWith('new');
    await settle();
    http.expectOne(`${base}/bill`).flush(failed, { status: 500, statusText: 'Error' });
    expect(await own).toMatchObject({ status: 500, messages: [{ code: 'INTERNAL_ERROR' }] });
    expect(dispatch).not.toHaveBeenCalled();

    const other = send(false);
    http.expectOne(`${base}/bill`).flush(failed, { status: 500, statusText: 'Error' });
    await other;
    expect(dispatch).toHaveBeenCalledOnce();
  });

  it('a refused refresh ends the session and the call fails (no endless retry)', async () => {
    const call = firstValueFrom(client.get(`${base}/a`));
    http.expectOne(`${base}/a`).flush(null, unauthorized);
    await settle();
    http.expectOne(`${base}/auth/refresh`).flush({ success: false, messages: [] }, unauthorized);

    await expect(call).rejects.toBeTruthy();
    expect(session.signedIn()).toBe(false);
  });

  it('a wrong password at sign-in is never answered with a refresh', async () => {
    const login = firstValueFrom(client.post(`${base}/auth/login`, {}));
    http.expectOne(`${base}/auth/login`).flush({ success: false, messages: [{ code: 'LOGIN_FAILED' }] }, unauthorized);
    await expect(login).rejects.toBeTruthy();
    http.expectNone(`${base}/auth/refresh`);
  });
  it('a refresh that answers another user (they signed in in another tab): the save is NOT sent again, and says why', async () => {
    const save = firstValueFrom(client.post(`${base}/sales/invoices`, { lines: [] }));
    http.expectOne(`${base}/sales/invoices`).flush(null, unauthorized);
    await settle();
    http.expectOne(`${base}/auth/refresh`).flush(ok({
      accessToken: 'ravi', expiresAt: new Date(Date.now() + 30 * 60_000).toISOString(),
      clientCode: 'DEV', userId: 'ravi', fullName: 'Ravi', branchId: 1, branchName: 'Main', role: 'CASHIER', permissions: [],
    }));

    await expect(save).rejects.toMatchObject({ status: 401, messages: [{ code: 'SESSION_NOT_SIGNED_IN' }] });
    http.expectNone(`${base}/sales/invoices`);
    expect(session.accessToken()).not.toBe('ravi');
    expect(session.otherUser()).toBe('Ravi');
  });

  it('once another user is named in cf_session, a 401 gets no refresh at all: the cookie is theirs', async () => {
    const raw = JSON.stringify({ clientCode: 'DEV', userId: 'ravi', fullName: 'Ravi', branchId: 1, branchName: 'Main', role: 'CASHIER', permissions: [] });
    localStorage.setItem('cf_session', raw);
    window.dispatchEvent(new StorageEvent('storage', { key: 'cf_session', newValue: raw }));
    const save = firstValueFrom(client.post(`${base}/sales/invoices`, { lines: [] }));
    const first = http.expectOne(`${base}/sales/invoices`);
    expect(first.request.headers.get('Authorization')).toBe('Bearer old'); // the tab's own token, while it lasts
    first.flush(null, unauthorized);
    await expect(save).rejects.toMatchObject({ status: 401, messages: [{ code: 'SESSION_NOT_SIGNED_IN' }] });
    http.expectNone(`${base}/auth/refresh`);
    http.expectNone(`${base}/sales/invoices`);
  });
});
