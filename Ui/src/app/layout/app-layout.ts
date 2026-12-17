import { ChangeDetectionStrategy, Component, DestroyRef, computed, inject, signal, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { MatMenu, MatMenuItem, MatMenuTrigger } from '@angular/material/menu';
import { Router, RouterLink, RouterLinkActive, RouterOutlet } from '@angular/router';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { SessionService } from '../core/auth/session.service';
import { MsgPipe } from '../shared/pipes/msg.pipe';
import { menuFor } from './app-menu';

/**
 * The app frame: a top bar (brand → home, the screen menu, the user) above the routed screen.
 * The frame is exactly the window's height and never scrolls; each screen scrolls inside its own
 * panels. Alt+M opens the menu and Alt+H goes home, registered as ScreenActions like every shortcut.
 */
@Component({
  selector: 'app-layout',
  imports: [RouterOutlet, RouterLink, RouterLinkActive, MatIcon, MatMenu, MatMenuItem, MatMenuTrigger, MsgPipe],
  templateUrl: './app-layout.html',
  styleUrl: './app-layout.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class AppLayout {
  // computed: re-filtered when the signed-in user or their permissions change.
  protected readonly menu = computed(() => menuFor((p) => this.session.can(p)));
  protected readonly session = inject(SessionService);
  private readonly router = inject(Router);
  private readonly trigger = viewChild.required(MatMenuTrigger);

  constructor() {
    inject(ScreenActionRegistry).register(
      [
        { id: 'appMenu', label: 'MENU_OPEN', shortcut: 'Alt+M', enabled: this.session.signedIn, run: () => this.trigger().openMenu() },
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
