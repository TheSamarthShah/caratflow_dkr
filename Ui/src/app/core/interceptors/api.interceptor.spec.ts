import { HttpClient, provideHttpClient, withInterceptors } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { firstValueFrom } from 'rxjs';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { environment } from '../../../environments/environment';
import { SessionService } from '../auth/session.service';
import { MessageService } from '../services/message.service';
import { apiInterceptor } from './api.interceptor';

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
        { provide: MessageService, useValue: { currentLang: () => 'en', dispatchMany: vi.fn() } },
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
});
