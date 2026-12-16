import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, inject, signal, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { SessionService } from '../../core/auth/session.service';
import { apiResponseOf } from '../../core/data/api-error';
import { MessageService } from '../../core/services/message.service';
import { APP_MENU } from '../../layout/app-menu';
import { MsgPipe } from '../../shared/pipes/msg.pipe';

/**
 * Home: the sign-in form when nobody is signed in, otherwise every screen as a card (APP_MENU, the
 * same list as the top bar menu). After signing in it returns to the screen the guard sent us from.
 */
@Component({
  selector: 'app-home',
  imports: [RouterLink, MatIcon, MsgPipe],
  templateUrl: './home.html',
  styleUrl: './home.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class Home {
  protected readonly menu = APP_MENU;
  protected readonly session = inject(SessionService);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);

  // Plain signals for three inputs: no forms library (AGENTS.md "Signals only").
  private readonly last = this.session.lastLogin();
  protected readonly clientCode = signal(this.last.clientCode);
  protected readonly loginName = signal(this.last.loginName);
  protected readonly password = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);

  private readonly clientInput = viewChild<ElementRef<HTMLInputElement>>('clientInput');
  private readonly loginInput = viewChild<ElementRef<HTMLInputElement>>('loginInput');
  private readonly injector = inject(Injector);
  private readonly passwordInput = viewChild<ElementRef<HTMLInputElement>>('passwordInput');

  constructor() {
    if (this.session.signedIn()) return;
    // The form's shape (client field or not) is known once the API answers; then the cursor goes where
    // typing is needed: the first empty field, or the password when the rest is remembered.
    void this.session.loadSignInOptions().then(() => afterNextRender(() => this.focusFirstEmpty(), { injector: this.injector }));
  }

  private focusFirstEmpty(): void {
    const needsClient = this.session.clientCodeRequired() !== false;
    const target = needsClient && !this.clientCode() ? this.clientInput()
      : !this.loginName() ? this.loginInput()
      : this.passwordInput();
    target?.nativeElement.focus();
  }

  protected async signIn(event: Event): Promise<void> {
    event.preventDefault(); // a <form> submit (Enter in any field) must not reload the page
    if (this.busy()) return;
    const needsClient = this.session.clientCodeRequired() !== false;
    if ((needsClient && !this.clientCode().trim()) || !this.loginName().trim() || !this.password()) {
      this.error.set(this.messages.resolve('FIELD_REQUIRED').text);
      return;
    }
    this.busy.set(true);
    this.error.set(null);
    try {
      await this.session.signIn(needsClient ? this.clientCode().trim() : null, this.loginName().trim(), this.password());
      this.password.set('');
      const next = this.route.snapshot.queryParamMap.get('next');
      // Only an in-app path: never follow an absolute URL someone put in the link.
      if (next?.startsWith('/') && !next.startsWith('//')) await this.router.navigateByUrl(next);
    } catch (e) {
      this.error.set(apiResponseOf(e)?.messages[0]?.text ?? this.messages.resolve('CF_LOAD_FAILED').text);
    } finally {
      this.busy.set(false);
    }
  }

  protected text(event: Event): string {
    return (event.target as HTMLInputElement).value;
  }
}
