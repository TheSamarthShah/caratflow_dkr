import { ChangeDetectionStrategy, Component, ElementRef, Injector, afterNextRender, computed, effect, inject, signal, untracked, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { isTypingTarget } from '@cf/ui/actions';
import { ActivatedRoute, Router, RouterLink } from '@angular/router';
import { isSignInAgainPage, SessionService } from '../../core/auth/session.service';
import { apiResponseOf } from '../../core/data/api-error';
import { MessageService } from '../../core/services/message.service';
import { menuFor } from '../../layout/app-menu';
import { AppMenuOpener } from '../../layout/app-menu-panel/app-menu-opener';
import { LanguagePicker } from '../../layout/language-picker/language-picker';
import { MsgPipe } from '../../shared/pipes/msg.pipe';

/**
 * Home: the sign-in form when nobody is signed in, otherwise every screen as a card (APP_MENU, the
 * same list as the top bar menu). After signing in it returns to the screen the guard sent us from.
 */
@Component({
  selector: 'app-home',
  imports: [RouterLink, MatIcon, MsgPipe, LanguagePicker],
  templateUrl: './home.html',
  styleUrl: './home.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
  // A document listener, not a ScreenAction: type-to-search reacts to ANY printable key, which the
  // registry's fixed shortcuts cannot express. It only runs while Home is on screen.
  host: { '(document:keydown)': 'typeToSearch($event)' },
})
export class Home {
  // computed: re-filtered when the signed-in user or their permissions change.
  protected readonly menu = computed(() => menuFor((p) => this.session.can(p)));
  protected readonly session = inject(SessionService);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly route = inject(ActivatedRoute);
  private readonly menuOpener = inject(AppMenuOpener);

  // Plain signals for three inputs: no forms library (AGENTS.md "Signals only").
  private readonly last = this.session.lastLogin();
  protected readonly clientCode = signal(this.last.clientCode);
  protected readonly loginName = signal(this.last.loginName);
  protected readonly password = signal('');
  protected readonly busy = signal(false);
  protected readonly error = signal<string | null>(null);
  /** The password was reset: the form asks for a new one before signing in (PASSWORD_CHANGE_REQUIRED, D14). */
  protected readonly mustChange = signal(false);
  protected readonly newPassword = signal('');
  protected readonly repeatPassword = signal('');
  private readonly newPasswordInput = viewChild<ElementRef<HTMLInputElement>>('newPasswordInput');

  private readonly clientInput = viewChild<ElementRef<HTMLInputElement>>('clientInput');
  private readonly loginInput = viewChild<ElementRef<HTMLInputElement>>('loginInput');
  private readonly injector = inject(Injector);
  private readonly passwordInput = viewChild<ElementRef<HTMLInputElement>>('passwordInput');

  constructor() {
    // effect(): runs now and again whenever signedIn() changes. Home is often created while signed in (sign-out
    // goes home first), so the sign-in form must be prepared when the session ends, not only at creation.
    // untracked(): the signals read inside prepareSignIn() must not re-run this effect.
    effect(() => {
      if (!this.session.signedIn()) untracked(() => this.prepareSignIn());
    });
  }

  /** A fresh sign-in form: remembered client and login, nothing else; then the API says whether a client code is asked. */
  private prepareSignIn(): void {
    const last = this.session.lastLogin();
    this.clientCode.set(last.clientCode);
    this.loginName.set(last.loginName);
    this.password.set('');
    this.newPassword.set('');
    this.repeatPassword.set('');
    this.mustChange.set(false);
    this.error.set(null);
    // The form's shape (client field or not) is known once the API answers; then the cursor goes where
    // typing is needed: the first empty field, or the password when the rest is remembered.
    void this.session.loadSignInOptions().then(() => afterNextRender(() => this.focusFirstEmpty(), { injector: this.injector }));
  }

  private focusFirstEmpty(): void {
    const needsClient = this.session.clientCodeRequired() === true;
    const target = needsClient && !this.clientCode() ? this.clientInput()
      : !this.loginName() ? this.loginInput()
      : this.passwordInput();
    target?.nativeElement.focus();
  }

  protected async signIn(event: Event): Promise<void> {
    event.preventDefault(); // a <form> submit (Enter in any field) must not reload the page
    // Until the API says whether a client code is asked (null), the form is not ready; after that the check
    // follows exactly what the form shows, so a hidden field is never "required".
    const askClient = this.session.clientCodeRequired();
    if (this.busy() || askClient === null) return;
    const needsClient = askClient;
    if ((needsClient && !this.clientCode().trim()) || !this.loginName().trim() || !this.password()) {
      this.error.set(this.messages.resolve('FIELD_REQUIRED').text);
      return;
    }
    if (this.mustChange()) {
      // The server checks length too; these two checks only save a round trip.
      if (this.newPassword().length < 8) return this.error.set(this.messages.resolve('PASSWORD_TOO_SHORT', { min: 8 }).text);
      if (this.newPassword() !== this.repeatPassword()) return this.error.set(this.messages.resolve('PASSWORD_MISMATCH').text);
    }
    this.busy.set(true);
    this.error.set(null);
    const client = needsClient ? this.clientCode().trim() : null;
    try {
      if (this.mustChange()) {
        await this.session.changeExpiredPassword(client, this.loginName().trim(), this.password(), this.newPassword());
      } else {
        await this.session.signIn(client, this.loginName().trim(), this.password());
      }
      this.password.set('');
      this.newPassword.set('');
      this.repeatPassword.set('');
      this.mustChange.set(false);
      if (isSignInAgainPage()) {
        // Opened by another tab's "Sign in again": that tab goes on by itself now. A window a script opened may close
        // itself; if the browser refuses, this tab just shows the menu.
        window.close();
        await this.router.navigateByUrl('/');
        return;
      }
      const next = this.route.snapshot.queryParamMap.get('next');
      // Only an in-app path: never follow an absolute URL someone put in the link.
      if (next?.startsWith('/') && !next.startsWith('//')) await this.router.navigateByUrl(next);
    } catch (e) {
      const message = apiResponseOf(e)?.messages[0];
      if (message?.code === 'PASSWORD_CHANGE_REQUIRED') {
        // The temporary password was right: keep it (in memory only) and ask for the new one.
        this.mustChange.set(true);
        afterNextRender(() => this.newPasswordInput()?.nativeElement.focus(), { injector: this.injector });
      } else {
        this.error.set(message?.text ?? this.messages.resolve('CF_LOAD_FAILED').text);
      }
    } finally {
      this.busy.set(false);
    }
  }

  /** Back from "choose a new password" to the plain sign-in form (e.g. a different login). */
  protected cancelChange(): void {
    this.mustChange.set(false);
    this.password.set('');
    this.newPassword.set('');
    this.repeatPassword.set('');
    this.error.set(null);
    afterNextRender(() => this.passwordInput()?.nativeElement.focus(), { injector: this.injector });
  }

  /**
   * Type-to-search: signed in, nothing typed into a field, and a printable key without Ctrl/Alt/Meta opens the
   * menu panel with that character in its search box. The key is claimed (preventDefault) and handed over, so it
   * is not typed twice; the next keys go straight into the box, which has the focus by then (also from a scanner).
   */
  protected typeToSearch(event: KeyboardEvent): void {
    if (!this.session.signedIn() || event.defaultPrevented || event.isComposing) return;
    if (event.ctrlKey || event.altKey || event.metaKey || event.key.length !== 1 || event.key === ' ') return;
    if (isTypingTarget(event.target)) return;
    if (this.menuOpener.open(event.key)) event.preventDefault();
  }

  protected text(event: Event): string {
    return (event.target as HTMLInputElement).value;
  }
}
