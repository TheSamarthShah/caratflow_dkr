import { NgTemplateOutlet } from '@angular/common';
import { ChangeDetectionStrategy, Component, ElementRef, afterNextRender, inject, signal, viewChild } from '@angular/core';
import { SessionService } from '../../../core/auth/session.service';
import { apiResponseOf } from '../../../core/data/api-error';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';

type Field = 'currentPassword' | 'newPassword' | 'repeatPassword';

/**
 * Change my password (D14). Three plain inputs held in signals (AGENTS.md: no forms library); Enter in any of
 * them submits. The server checks the current password (throttled like sign-in) and the rules, ends every
 * other session of this login and keeps this one signed in.
 */
@Component({
  selector: 'app-change-password',
  imports: [NgTemplateOutlet, MsgPipe],
  templateUrl: './change-password.html',
  styleUrl: './change-password.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class ChangePassword {
  private readonly session = inject(SessionService);
  private readonly messages = inject(MessageService);

  protected readonly currentPassword = signal('');
  protected readonly newPassword = signal('');
  protected readonly repeatPassword = signal('');
  protected readonly busy = signal(false);
  protected readonly done = signal(false);
  /** Field → resolved message, from the server's INLINE errors or the two local checks. */
  protected readonly errors = signal<Partial<Record<Field, string>>>({});
  protected readonly formError = signal<string | null>(null);

  private readonly firstInput = viewChild<ElementRef<HTMLInputElement>>('firstInput');

  constructor() {
    afterNextRender(() => this.firstInput()?.nativeElement.focus());
  }

  protected async submit(event: Event): Promise<void> {
    event.preventDefault();
    if (this.busy()) return;
    this.formError.set(null);
    this.done.set(false);

    const local: Partial<Record<Field, string>> = {};
    if (!this.currentPassword()) local.currentPassword = this.messages.resolve('FIELD_REQUIRED').text;
    if (this.newPassword().length < 8) local.newPassword = this.messages.resolve('PASSWORD_TOO_SHORT', { min: 8 }).text;
    else if (this.newPassword() !== this.repeatPassword()) local.repeatPassword = this.messages.resolve('PASSWORD_MISMATCH').text;
    this.errors.set(local);
    if (Object.keys(local).length) return;

    this.busy.set(true);
    try {
      await this.session.changePassword(this.currentPassword(), this.newPassword());
      this.currentPassword.set('');
      this.newPassword.set('');
      this.repeatPassword.set('');
      this.done.set(true);
    } catch (e) {
      const messages = apiResponseOf(e)?.messages ?? [];
      const inline: Partial<Record<Field, string>> = {};
      for (const m of messages) {
        if (m.field === 'currentPassword' || m.field === 'newPassword') inline[m.field] = m.text;
      }
      this.errors.set(inline);
      // Field-less INLINE messages (and offline) are not toasted by the interceptor: show them here.
      if (!Object.keys(inline).length) this.formError.set(messages[0]?.text ?? this.messages.resolve('CF_SAVE_FAILED').text);
    } finally {
      this.busy.set(false);
    }
  }

  protected text(event: Event): string {
    return (event.target as HTMLInputElement).value;
  }
}
