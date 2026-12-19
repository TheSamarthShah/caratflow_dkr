import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { environment } from '../../../environments/environment';
import { Permission } from './permissions';
import { SessionService } from './session.service';

/** A JWT whose payload carries the claims the draft scope reads (cid, uid). Signature is irrelevant here. */
const jwt = (uid: string) => `x.${btoa(JSON.stringify({ cid: '1', uid })).replace(/=+$/, '')}.y`;
const token = jwt('admin');
const future = new Date(Date.now() + 30 * 60_000).toISOString();
const ok = <T>(data: T) => ({ success: true, messages: [], traceId: 't', timestamp: '', data });
const loginData = (accessToken = token, permissions: string[] = [Permission.ratesView, Permission.ratesAdd]) => ({
  accessToken, expiresAt: future, clientCode: 'DEV', userId: 'admin', fullName: 'Admin', branchId: 1, branchName: 'Main',
  role: 'MANAGER', permissions,
});

describe('SessionService', () => {
  let http: HttpTestingController;
  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => {
    http.verify();
    localStorage.clear();
  });

  async function signedIn(): Promise<SessionService> {
    const session = TestBed.inject(SessionService);
    const done = session.signIn('DEV', 'admin', 'secret');
    http.expectOne(`${environment.apiBaseUrl}/auth/login`).flush(ok(loginData()));
    await done;
    return session;
  }

  it('signs in: the token stays in memory, never in browser storage; remembers client + login, never the password', async () => {
    const session = TestBed.inject(SessionService);
    const done = session.signIn('DEV', 'admin', 'secret');
    const req = http.expectOne(`${environment.apiBaseUrl}/auth/login`);
    expect(req.request.body).toEqual({ clientCode: 'DEV', loginName: 'admin', password: 'secret' });
    req.flush(ok(loginData()));
    await done;

    expect(session.signedIn()).toBe(true);
    expect(session.accessToken()).toBe(token);
    expect(session.session()).toMatchObject({ fullName: 'Admin', branchName: 'Main', role: 'MANAGER' });
    const stored = JSON.stringify({ ...localStorage });
    expect(stored).not.toContain(token);
    expect(stored).not.toContain('secret');
    expect(session.lastLogin()).toEqual({ clientCode: 'DEV', loginName: 'admin' });
  });

  it('can(): answers from the permissions the server sent', async () => {
    const session = await signedIn();
    expect(session.can(Permission.ratesAdd)).toBe(true);
    expect(session.can(Permission.ratesAddAllBranches)).toBe(false);
  });

  it('signs out: ends the server session, forgets the user and clears only their drafts', async () => {
    localStorage.setItem('cf.draft.1:admin.party.new', '{}');
    localStorage.setItem('cf.draft.1:cashier.party.new', '{}');
    const session = await signedIn();

    const done = session.signOut();
    expect(session.signedIn()).toBe(false);
    const logout = http.expectOne(`${environment.apiBaseUrl}/auth/logout`);
    expect(logout.request.headers.get('X-CF-Refresh')).toBe('1');
    expect(logout.request.withCredentials).toBe(true);
    logout.flush(ok(true));
    await done;

    expect(localStorage.getItem('cf_session')).toBeNull();
    expect(localStorage.getItem('cf.draft.1:admin.party.new')).toBeNull();
    expect(localStorage.getItem('cf.draft.1:cashier.party.new')).toBe('{}');
  });

  it('refresh: callers at the same moment share ONE request, and all get the new token', async () => {
    const session = await signedIn();
    const fresh = jwt('admin') + 'fresh';

    const a = session.refresh();
    const b = session.refresh();
    const req = http.expectOne(`${environment.apiBaseUrl}/auth/refresh`);
    expect(req.request.headers.get('X-CF-Refresh')).toBe('1');
    expect(req.request.headers.has('Authorization')).toBe(false); // the cookie is the credential here
    req.flush(ok(loginData(fresh)));

    expect(await Promise.all([a, b])).toEqual([true, true]);
    expect(session.accessToken()).toBe(fresh);
  });

  it('refresh refused (401): the session is over', async () => {
    const session = await signedIn();
    const done = session.refresh();
    http.expectOne(`${environment.apiBaseUrl}/auth/refresh`).flush({ success: false, messages: [] }, { status: 401, statusText: 'Unauthorized' });

    expect(await done).toBe(false);
    expect(session.signedIn()).toBe(false);
    expect(localStorage.getItem('cf_session')).toBeNull();
  });

  it('refresh while offline keeps the session (not the user\'s fault)', async () => {
    const session = await signedIn();
    const done = session.refresh();
    http.expectOne(`${environment.apiBaseUrl}/auth/refresh`).error(new ProgressEvent('error'));

    expect(await done).toBe(false);
    expect(session.signedIn()).toBe(true);
  });

  it('a failed refresh is retried after 5 s, 10 s, then every 30 s, all inside the server\'s 60 s grace; success starts over', async () => {
    // Why: a lost refresh response leaves the browser with the replaced cookie. The server accepts it back for
    // 60 s only, so the first retries must come quickly.
    vi.useFakeTimers();
    try {
      const session = await signedIn();
      const url = `${environment.apiBaseUrl}/auth/refresh`;
      const fail = async () => {
        http.expectOne(url).error(new ProgressEvent('error'));
        await vi.advanceTimersByTimeAsync(0);
      };
      const nothingFor = async (ms: number) => {
        await vi.advanceTimersByTimeAsync(ms - 1);
        http.expectNone(url);
        await vi.advanceTimersByTimeAsync(1);
      };

      void session.refresh();
      await fail();
      await nothingFor(5_000);
      await fail();
      await nothingFor(10_000);
      await fail();
      await nothingFor(30_000);
      await fail();
      await nothingFor(30_000);
      http.expectOne(url).flush(ok(loginData()));
      await vi.advanceTimersByTimeAsync(0);
      expect(session.signedIn()).toBe(true);

      void session.refresh(); // a later failure starts the sequence over
      await fail();
      await nothingFor(5_000);
      http.expectOne(url).flush(ok(loginData()));
      await vi.advanceTimersByTimeAsync(0);
    } finally {
      vi.useRealTimers();
    }
  });

  it('restore: a browser that was signed in gets a token from the cookie; others send nothing', async () => {
    localStorage.setItem('cf_token', 'old-build-token');
    const session = TestBed.inject(SessionService);
    await session.restore();
    http.expectNone(`${environment.apiBaseUrl}/auth/refresh`);
    expect(localStorage.getItem('cf_token')).toBeNull(); // tokens no longer live in storage

    localStorage.setItem('cf_session', JSON.stringify({ fullName: 'Admin' }));
    const done = session.restore();
    http.expectOne(`${environment.apiBaseUrl}/auth/refresh`).flush(ok(loginData()));
    await done;
    expect(session.signedIn()).toBe(true);
  });

  it('single-client mode: asks the API whether a client code is needed, then signs in without one', async () => {
    const session = TestBed.inject(SessionService);
    expect(session.clientCodeRequired()).toBeNull(); // unknown until the API answers
    const loaded = session.loadSignInOptions();
    http.expectOne(`${environment.apiBaseUrl}/auth/options`).flush(ok({ clientCodeRequired: false }));
    await loaded;
    expect(session.clientCodeRequired()).toBe(false);

    const done = session.signIn(null, 'admin', 'secret');
    const req = http.expectOne(`${environment.apiBaseUrl}/auth/login`);
    expect(req.request.body).toEqual({ clientCode: null, loginName: 'admin', password: 'secret' });
    req.flush(ok(loginData()));
    await done;
    expect(session.lastLogin()).toEqual({ clientCode: '', loginName: 'admin' });
  });
});
