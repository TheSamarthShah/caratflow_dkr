import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { provideRouter } from '@angular/router';
import { expect, it, vi } from 'vitest';
import { SessionService } from '../../core/auth/session.service';
import { provideCfUi } from '../../cf-ui.providers';
import { Home } from './home';

/** A session that is signed in when Home is created, as after "sign out" from another screen. */
function fakeSession() {
  const signedIn = signal(true);
  const clientCodeRequired = signal<boolean | null>(null);
  return {
    signedIn,
    session: () => (signedIn() ? { fullName: 'Owner', branchName: 'Main' } : null),
    clientCodeRequired,
    can: () => true,
    lastLogin: () => ({ clientCode: '', loginName: 'owner' }),
    loadSignInOptions: vi.fn(async () => clientCodeRequired.set(false)), // single-client: no client code asked
    signIn: vi.fn(async () => undefined),
  };
}

it('signing out on a page created while signed in shows a working sign-in form', async () => {
  const session = fakeSession();
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(), provideRouter([]),
      { provide: SessionService, useValue: session },
    ],
  });
  const fixture = TestBed.createComponent(Home);
  fixture.detectChanges();
  expect(session.loadSignInOptions).not.toHaveBeenCalled();

  session.signedIn.set(false);
  fixture.detectChanges();
  await fixture.whenStable();
  fixture.detectChanges();
  expect(session.loadSignInOptions).toHaveBeenCalledOnce();

  const root = fixture.nativeElement as HTMLElement;
  expect(root.querySelector('[data-cf-field="clientCode"]')).toBeNull();
  const password = root.querySelector<HTMLInputElement>('[data-cf-field="password"]')!;
  password.value = 'Test@12345';
  password.dispatchEvent(new Event('input'));
  root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
  await fixture.whenStable();
  fixture.detectChanges();

  // No hidden client code is "required": the sign-in goes out without one.
  expect(session.signIn).toHaveBeenCalledWith(null, 'owner', 'Test@12345');
  expect(root.querySelector('[role="alert"]')).toBeNull();
});
