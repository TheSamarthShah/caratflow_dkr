import { provideHttpClient } from '@angular/common/http';
import { HttpTestingController, provideHttpClientTesting } from '@angular/common/http/testing';
import { ErrorHandler } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { beforeEach, describe, expect, it, vi } from 'vitest';
import { environment } from '../../../../environments/environment';
import { TempPasswordPresenter } from './temp-password-dialog/temp-password.presenter';
import { UserDataSource } from './user.data-source';

describe('UserDataSource', () => {
  let source: UserDataSource;
  let http: HttpTestingController;
  const show = vi.fn<TempPasswordPresenter['show']>();
  const handleError = vi.fn();
  const url = (path: string) => `${environment.apiBaseUrl}/${path}`;
  const answer = (data: object) => ({ success: true, data, messages: [], traceId: 't', timestamp: '' });

  beforeEach(() => {
    show.mockReset().mockResolvedValue();
    handleError.mockReset();
    TestBed.configureTestingModule({
      providers: [
        provideHttpClient(), provideHttpClientTesting(), UserDataSource,
        { provide: TempPasswordPresenter, useValue: { show } },
        { provide: ErrorHandler, useValue: { handleError } },
      ],
    });
    source = TestBed.inject(UserDataSource);
    http = TestBed.inject(HttpTestingController);
  });

  it('shows the first password of a new user before the save completes, and never sends server-owned fields', async () => {
    const saved = source.save({
      add: [{ id: 'ravi', fullName: 'Ravi Shah', role: 'CASHIER', branchId: 1, isActive: true, hasLogin: false, branchName: 'Main' }],
      update: [],
      delete: [],
    });
    const req = http.expectOne(url('users/save'));
    expect(req.request.body.add[0]).toEqual({ id: 'ravi', fullName: 'Ravi Shah', role: 'CASHIER', branchId: 1, isActive: true });
    req.flush(answer({ insertedKeys: ['ravi'], rowVersions: { ravi: 1 }, temporaryPassword: 'K7mP2xQ9tR' }));

    expect(await saved).toEqual({ ok: true, messages: [], insertedKeys: ['ravi'], rowVersions: { ravi: 1 } });
    expect(show).toHaveBeenCalledWith({ kind: 'created', name: 'Ravi Shah', login: 'ravi', password: 'K7mP2xQ9tR' });
  });

  it('shows nothing when the save hands out no password (an edit)', async () => {
    const saved = source.save({ add: [], update: [{ id: 'ravi', fullName: 'Ravi', rowVersion: 1 }], delete: [] });
    http.expectOne(url('users/save')).flush(answer({ insertedKeys: [], rowVersions: { ravi: 2 }, temporaryPassword: null }));

    expect((await saved).ok).toBe(true);
    expect(show).not.toHaveBeenCalled();
  });

  it('a failing dialog does not turn a saved user into "not saved"', async () => {
    show.mockRejectedValue(new Error('chunk failed to load'));
    const saved = source.save({ add: [{ id: 'ravi', fullName: 'Ravi' }], update: [], delete: [] });
    http.expectOne(url('users/save')).flush(answer({ insertedKeys: ['ravi'], rowVersions: { ravi: 1 }, temporaryPassword: 'K7mP2xQ9tR' }));

    expect((await saved).ok).toBe(true);
    expect(handleError).toHaveBeenCalledOnce();
  });
});
