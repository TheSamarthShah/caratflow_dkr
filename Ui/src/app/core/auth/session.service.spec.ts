import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it } from 'vitest';
import { environment } from '../../../environments/environment';
import { SessionService } from './session.service';

/** A JWT whose payload carries the claims the draft scope reads (cid, uid). Signature is irrelevant here. */
const token = `x.${btoa(JSON.stringify({ cid: '1', uid: 'admin' })).replace(/=+$/, '')}.y`;
const future = new Date(Date.now() + 3_600_000).toISOString();

describe('SessionService', () => {
  let http: HttpTestingController;
  beforeEach(() => {
    localStorage.clear();
    TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
    http = TestBed.inject(HttpTestingController);
  });
  afterEach(() => localStorage.clear());

  it('signs in: stores the token and display info, remembers client + login but never the password', async () => {
    const session = TestBed.inject(SessionService);
    const done = session.signIn('DEV', 'admin', 'secret');
    const req = http.expectOne(`${environment.apiBaseUrl}/auth/login`);
    expect(req.request.body).toEqual({ clientCode: 'DEV', loginName: 'admin', password: 'secret' });
    req.flush({
      success: true, messages: [], traceId: 't', timestamp: '',
      data: { accessToken: token, expiresAt: future, clientCode: 'DEV', userId: 'admin', fullName: 'Admin', branchId: 1, branchName: 'Main' },
    });
    await done;

    expect(session.signedIn()).toBe(true);
    expect(session.session()).toMatchObject({ fullName: 'Admin', branchName: 'Main' });
    expect(localStorage.getItem('cf_token')).toBe(token);
    expect(JSON.stringify({ ...localStorage })).not.toContain('secret');
    expect(session.lastLogin()).toEqual({ clientCode: 'DEV', loginName: 'admin' });
  });

  it("signs out: forgets the token and clears only this user's drafts", () => {
    localStorage.setItem('cf_token', token);
    localStorage.setItem('cf_session', JSON.stringify({ fullName: 'Admin', expiresAt: future }));
    localStorage.setItem('cf.draft.1:admin.party.new', '{}');
    localStorage.setItem('cf.draft.1:cashier.party.new', '{}');
    const session = TestBed.inject(SessionService);
    expect(session.signedIn()).toBe(true);

    session.signOut();
    expect(session.signedIn()).toBe(false);
    expect(localStorage.getItem('cf_token')).toBeNull();
    expect(localStorage.getItem('cf.draft.1:admin.party.new')).toBeNull();
    expect(localStorage.getItem('cf.draft.1:cashier.party.new')).toBe('{}');
  });

  it('single-client mode: asks the API whether a client code is needed, then signs in without one', async () => {
    const session = TestBed.inject(SessionService);
    expect(session.clientCodeRequired()).toBeNull(); // unknown until the API answers
    const loaded = session.loadSignInOptions();
    http.expectOne(`${environment.apiBaseUrl}/auth/options`)
      .flush({ success: true, messages: [], traceId: 't', timestamp: '', data: { clientCodeRequired: false } });
    await loaded;
    expect(session.clientCodeRequired()).toBe(false);

    const done = session.signIn(null, 'admin', 'secret');
    const req = http.expectOne(`${environment.apiBaseUrl}/auth/login`);
    expect(req.request.body).toEqual({ clientCode: null, loginName: 'admin', password: 'secret' });
    req.flush({
      success: true, messages: [], traceId: 't', timestamp: '',
      data: { accessToken: token, expiresAt: future, clientCode: 'DEV', userId: 'admin', fullName: 'Admin', branchId: 1, branchName: 'Main' },
    });
    await done;
    expect(session.lastLogin()).toEqual({ clientCode: '', loginName: 'admin' });
  });

  it('treats an expired session as signed out', () => {
    localStorage.setItem('cf_token', token);
    localStorage.setItem('cf_session', JSON.stringify({ fullName: 'Admin', expiresAt: new Date(Date.now() - 1000).toISOString() }));
    expect(TestBed.inject(SessionService).signedIn()).toBe(false);
  });
});
