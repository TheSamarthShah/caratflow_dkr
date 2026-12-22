import { computed, effect, inject, Injectable, untracked } from '@angular/core';
import { GridQuery } from '@cf/ui/core';
import { SessionService } from '../../../core/auth/session.service';
import { branchScopeFromToken } from '../../../core/data/branch-scope';

/** What the posted bills list needs to look the same after a trip to a bill and back. */
export interface PostedBillsSnapshot {
  /** The applied filters. A date the user never typed stays null ("today"), never a fixed day. */
  readonly filters: Readonly<Record<string, unknown>>;
  /** The grid's page, page size and sort. */
  readonly query: GridQuery;
  /** The bill that was opened: selected again if it is still on that page. */
  readonly openedId: number | null;
}

/**
 * Keeps the posted bills list's state while the user opens a bill (the list component is destroyed on navigation).
 * Root-level, so it outlives the screen; memory only, never storage.
 *
 * It belongs to ONE client, user and branch (the token's cid, uid and bid). Signing out, an expired session, or a
 * token for someone or somewhere else drops it: an effect watches the token, and `restore()` checks again, so even
 * a change the effect has not run for yet never hands the old branch's filters to the new one.
 */
@Injectable({ providedIn: 'root' })
export class PostedBillsState {
  private readonly session = inject(SessionService);
  private readonly scope = computed(() => branchScopeFromToken(this.session.accessToken()));
  private saved: { scope: string; snapshot: PostedBillsSnapshot } | null = null;

  constructor() {
    effect(() => {
      const scope = this.scope();
      // untracked: only the token decides when this runs. Signed out and back in as the same user still drops it,
      // because the effect sees the null token in between.
      untracked(() => { if (this.saved && this.saved.scope !== scope) this.saved = null; });
    });
  }

  save(snapshot: PostedBillsSnapshot): void {
    const scope = this.scope();
    // structuredClone: the screen's later changes to its own objects must not change what was saved.
    this.saved = scope ? { scope, snapshot: structuredClone(snapshot) } : null;
  }

  restore(): PostedBillsSnapshot | null {
    if (this.saved && this.saved.scope !== this.scope()) this.saved = null;
    return this.saved ? structuredClone(this.saved.snapshot) : null;
  }
}
