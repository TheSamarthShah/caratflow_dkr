import { ChangeDetectionStrategy, Component, computed, inject } from '@angular/core';
import { CfBanner } from '@cf/ui/feedback';
import { SessionService } from '../../core/auth/session.service';
import { MsgPipe } from '../../shared/pipes/msg.pipe';

const time = new Intl.DateTimeFormat('en-IN', { hour: '2-digit', minute: '2-digit', hour12: false, timeZone: 'Asia/Kolkata' });

/**
 * Says whose this tab is when the browser's sign-in is no longer its own (SessionService "Another user"): someone else
 * signed in in another tab, or this tab's sign-in ended. The screen below keeps its work either way.
 */
@Component({
  selector: 'app-session-banner',
  imports: [CfBanner, MsgPipe],
  templateUrl: './session-banner.html',
  styleUrl: './session-banner.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class SessionBanner {
  private readonly session = inject(SessionService);

  protected readonly state = computed(() => {
    const owner = this.session.tabOwner();
    if (!owner) return null;
    const other = this.session.otherUser();
    const until = this.session.ownUntil();
    if (other) {
      return {
        code: until ? 'SESSION_OTHER_USER_UNTIL' : 'SESSION_OTHER_USER_ENDED',
        params: { other, owner: owner.fullName, until: until ? time.format(until) : '' },
      };
    }
    return this.session.signedIn() ? null : { code: 'SESSION_TAB_ENDED', params: { owner: owner.fullName, other: '', until: '' } };
  });

  /**
   * The sign-in in a NEW tab, so this one keeps its screen and its work. When the same person signs in there, this tab
   * goes on by itself (SessionService); nothing is sent by itself. `noopener`: the new tab gets no handle on this one.
   */
  protected signInAgain(): void {
    this.session.prepareSignInAgain();
    window.open('/?again=1', '_blank', 'noopener');
  }
}
