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
  describe('another user in this browser (tabs share one refresh cookie)', () => {
    const ravi = { clientCode: 'DEV', userId: 'ravi', fullName: 'Ravi', branchId: 1, branchName: 'Main', role: 'CASHIER', permissions: [] };
    const raviData = () => ({ ...loginData(jwt('ravi')), userId: 'ravi', fullName: 'Ravi' });
    /** What another tab does when it signs in or refreshes: writes cf_session, and this tab gets a storage event. */
    const otherTabWrites = (value: object | null) => {
      const raw = value === null ? null : JSON.stringify(value);
      if (raw === null) localStorage.removeItem('cf_session');
      else localStorage.setItem('cf_session', raw);
      window.dispatchEvent(new StorageEvent('storage', { key: 'cf_session', newValue: raw }));
    };
    const refreshUrl = `${environment.apiBaseUrl}/auth/refresh`;

    it('a refresh that answers another user never takes over the tab, and cf_session is left alone', async () => {
      const session = await signedIn();
      localStorage.setItem('cf_session', JSON.stringify(ravi)); // Ravi signed in elsewhere; the event was missed
      const done = session.refresh();
      http.expectOne(refreshUrl).flush(ok(raviData()));

      expect(await done).toBe(false);
      expect(session.accessToken()).toBe(token); // still Admin's own token, never Ravi's
      expect(session.otherUser()).toBe('Ravi');
      expect(session.tabOwner()?.userId).toBe('admin');
      expect(JSON.parse(localStorage.getItem('cf_session')!).userId).toBe('ravi');
    });

    it('the storage event names the new user: noticed at once, without a request; the own token works until it expires', async () => {
      vi.useFakeTimers();
      try {
        const session = await signedIn();
        otherTabWrites(ravi);
        http.expectNone(refreshUrl);
        expect(session.otherUser()).toBe('Ravi');
        expect(session.accessToken()).toBe(token);
        expect(session.ownUntil()).toBe(Date.parse(future));

        await vi.advanceTimersByTimeAsync(31 * 60_000); // past the token's end: no refresh with Ravi's cookie
        http.expectNone(refreshUrl);
        expect(session.accessToken()).toBeNull();
        expect(session.tabOwner()?.userId).toBe('admin');
        expect(JSON.parse(localStorage.getItem('cf_session')!).userId).toBe('ravi');
      } finally {
        vi.useRealTimers();
      }
    });

    it('a missed event is caught when the tab gets the focus again', async () => {
      const session = await signedIn();
      localStorage.setItem('cf_session', JSON.stringify(ravi));
      window.dispatchEvent(new Event('focus'));
      expect(session.otherUser()).toBe('Ravi');
      http.expectNone(refreshUrl);
    });

    it('sign-out in such a tab is local only: no logout call (it would end Ravi\'s session), cf_session untouched', async () => {
      const session = await signedIn();
      otherTabWrites(ravi);
      await session.signOut();
      http.expectNone(`${environment.apiBaseUrl}/auth/logout`);
      expect(session.signedIn()).toBe(false);
      expect(session.tabOwner()).toBeNull();
      expect(JSON.parse(localStorage.getItem('cf_session')!).userId).toBe('ravi');
    });

    it('such a tab never refreshes with the cookie, never writes cf_session, and refuses to change a password', async () => {
      const session = await signedIn();
      otherTabWrites(ravi);
      expect(await session.refresh()).toBe(false); // e.g. a 401: the own token is over
      http.expectNone(refreshUrl);
      expect(session.accessToken()).toBeNull();

      await session.syncPermissions();
      await expect(session.changePassword('old-pass', 'new-pass-1')).rejects.toMatchObject({ messages: [{ code: 'SESSION_OTHER_USER' }] });
      http.expectNone(`${environment.apiBaseUrl}/auth/password`);
      expect(JSON.parse(localStorage.getItem('cf_session')!).userId).toBe('ravi');
    });

    it('when the tab\'s own user signs in again elsewhere, it takes the session back (one refresh) and goes on', async () => {
      const session = await signedIn();
      otherTabWrites(ravi);
      otherTabWrites({ ...ravi, userId: 'admin', fullName: 'Admin' });
      http.expectOne(refreshUrl).flush(ok(loginData(token + 'again')));
      await Promise.resolve();
      await Promise.resolve();
      expect(session.otherUser()).toBeNull();
      expect(session.accessToken()).toBe(token + 'again');
    });

    it('another branch of the same user is another sign-in too', async () => {
      const session = await signedIn();
      otherTabWrites({ ...ravi, userId: 'admin', fullName: 'Admin', branchId: 2, branchName: 'Mumbai' });
      expect(session.otherUser()).toBe('Admin');
    });

    it('the same user in two tabs works as before: their refresh changes nothing here, their sign-out signs out here', async () => {
      const session = await signedIn();
      otherTabWrites({ ...ravi, userId: 'admin', fullName: 'Admin', role: 'OWNER' });
      http.expectNone(refreshUrl);
      expect(session.otherUser()).toBeNull();
      expect(session.signedIn()).toBe(true);
      otherTabWrites(null);
      expect(session.signedIn()).toBe(false);
    });
  });
  describe('signing in again after the session ended (the screen kept its work)', () => {
    const refreshUrl = `${environment.apiBaseUrl}/auth/refresh`;

    it('the tab keeps its owner when the session ends, and goes on by itself once the same person signs in elsewhere', async () => {
      const session = await signedIn();
      const done = session.refresh();
      http.expectOne(refreshUrl).flush({ success: false, messages: [] }, { status: 401, statusText: 'Unauthorized' });
      await done;
      expect(session.signedIn()).toBe(false);
      expect(session.tabOwner()?.userId).toBe('admin');

      const raw = JSON.stringify({ clientCode: 'DEV', userId: 'admin', fullName: 'Admin', branchId: 1, branchName: 'Main', role: 'MANAGER', permissions: [] });
      localStorage.setItem('cf_session', raw);
      window.dispatchEvent(new StorageEvent('storage', { key: 'cf_session', newValue: raw }));
      http.expectOne(refreshUrl).flush(ok(loginData(token + 'back')));
      await Promise.resolve();
      await Promise.resolve();
      expect(session.accessToken()).toBe(token + 'back');
    });

    it('prepareSignInAgain(): the sign-in form of the new tab is filled with this tab\'s login, never through the address', async () => {
      const session = await signedIn();
      localStorage.setItem('cf_last_login', JSON.stringify({ clientCode: 'DEV', loginName: 'ravi' }));
      session.prepareSignInAgain();
      expect(session.lastLogin()).toEqual({ clientCode: 'DEV', loginName: 'admin' });
    });

    it('restore() on the "sign in again" page (?again=1) sends no refresh: the cookie may be someone else\'s', async () => {
      localStorage.setItem('cf_session', JSON.stringify({ clientCode: 'DEV', userId: 'ravi', fullName: 'Ravi' }));
      history.replaceState(null, '', '/?again=1');
      try {
        await TestBed.inject(SessionService).restore();
        http.expectNone(refreshUrl);
      } finally {
        history.replaceState(null, '', '/');
      }
    });
  });
});
