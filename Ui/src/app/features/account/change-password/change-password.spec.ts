import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { beforeEach, expect, it, vi } from 'vitest';
import { SessionService } from '../../../core/auth/session.service';
import { provideCfUi } from '../../../cf-ui.providers';
import { ChangePassword } from './change-password';

const changePassword = vi.fn<(current: string, next: string) => Promise<void>>();

beforeEach(() => {
  changePassword.mockReset();
  TestBed.configureTestingModule({
    providers: [
      provideHttpClient(), provideHttpClientTesting(), provideCfUi(),
      { provide: SessionService, useValue: { changePassword } },
    ],
  });
});

function render() {
  const fixture = TestBed.createComponent(ChangePassword);
  fixture.detectChanges();
  const root = fixture.nativeElement as HTMLElement;
  const type = (field: string, value: string) => {
    const input = root.querySelector<HTMLInputElement>(`[data-cf-field="${field}"]`)!;
    input.value = value;
    input.dispatchEvent(new Event('input'));
    fixture.detectChanges(); // the app re-renders after each signal change; the test does it by hand
  };
  const submit = async () => {
    root.querySelector('form')!.dispatchEvent(new Event('submit', { cancelable: true }));
    await fixture.whenStable();
    fixture.detectChanges();
  };
  return { root, type, submit };
}

it('checks length and the repeated password before calling the server', async () => {
  const { root, type, submit } = render();
  type('currentPassword', 'old-password');
  type('newPassword', 'new-password-1');
  type('repeatPassword', 'new-password-2');
  await submit();

  expect(changePassword).not.toHaveBeenCalled();
  expect(root.querySelectorAll('[role="alert"]')).toHaveLength(1);
  expect(root.querySelector('[data-cf-field="repeatPassword"]')!.closest('label')!.classList).toContain('cf-field--invalid');
});

it('shows a wrong current password under its field', async () => {
  changePassword.mockRejectedValue({ success: false, messages: [{ code: 'PASSWORD_CURRENT_WRONG', field: 'currentPassword', text: 'Wrong' }] });
  const { root, type, submit } = render();
  type('currentPassword', 'not-it');
  type('newPassword', 'new-password-1');
  type('repeatPassword', 'new-password-1');
  await submit();

  expect(changePassword).toHaveBeenCalledWith('not-it', 'new-password-1');
  const label = root.querySelector('[data-cf-field="currentPassword"]')!.closest('label')!;
  expect(label.textContent).toContain('Wrong');
  expect(root.querySelector('[data-cf-field="passwordChanged"]')).toBeNull();
});

it('clears the fields and confirms after a change', async () => {
  changePassword.mockResolvedValue();
  const { root, type, submit } = render();
  type('currentPassword', 'old-password');
  type('newPassword', 'new-password-1');
  type('repeatPassword', 'new-password-1');
  await submit();

  expect(root.querySelector('[data-cf-field="passwordChanged"]')).toBeTruthy();
  expect(root.querySelector<HTMLInputElement>('[data-cf-field="newPassword"]')!.value).toBe('');
});
