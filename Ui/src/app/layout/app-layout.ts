import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, signal, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { Router, RouterLink, RouterOutlet } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { SessionService } from '../core/auth/session.service';
import { MsgPipe } from '../shared/pipes/msg.pipe';
import { APP_MENU_PANEL_ID, AppMenuPanel } from './app-menu-panel/app-menu-panel';
import { menuFor } from './app-menu';
import { LanguagePicker } from './language-picker/language-picker';
import { RateChips } from './rate-chips/rate-chips';
import { SessionBanner } from './session-banner/session-banner';

/**
 * The app frame: a top bar (brand → home, the screen menu, the user) above the routed screen.
 * The frame is exactly the window's height and never scrolls; each screen scrolls inside its own
 * panels. Alt+M opens the menu panel and Alt+H goes home, registered as ScreenActions like every shortcut.
 */
@Component({
  selector: 'app-layout',
  imports: [RouterOutlet, RouterLink, MatIcon, MsgPipe, AppMenuPanel, LanguagePicker, RateChips, SessionBanner],
  templateUrl: './app-layout.html',
  styleUrl: './app-layout.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AppLayout {
  // computed: re-filtered when the signed-in user or their permissions change.
  protected readonly menu = computed(() => menuFor((p) => this.session.can(p)));
  protected readonly session = inject(SessionService);
  protected readonly menuPanelId = APP_MENU_PANEL_ID;
  private readonly router = inject(Router);
  private readonly panel = viewChild(AppMenuPanel);

  constructor() {
    inject(ScreenActionRegistry).register(
      [
        // While the panel is open its own modal scope owns Alt+M (to close it); this one only opens it.
        { id: 'appMenu', label: 'MENU_OPEN', shortcut: 'Alt+M', enabled: this.session.signedIn, run: () => this.panel()?.toggle() },
        { id: 'home', label: 'MENU_HOME', shortcut: 'Alt+H', enabled: signal(true), run: () => this.router.navigateByUrl('/') },
      ],
      { destroyRef: inject(DestroyRef) },
    );
  }

  /** Leave the screen first: its unsaved-changes guard may say no, and then we stay signed in. */
  protected async signOut(): Promise<void> {
    // Already home: navigating to the same URL is ignored and resolves false, which is not a guard refusal.
    const home = this.router.isActive('/', { paths: 'exact', queryParams: 'ignored', fragment: 'ignored', matrixParams: 'ignored' });
    if (home || (await this.router.navigateByUrl('/'))) this.session.signOut();
  }
}
