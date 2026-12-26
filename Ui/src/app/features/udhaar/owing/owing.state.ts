import { computed, effect, inject, Injectable, untracked } from '@angular/core';
import { GridQuery } from '@cf/ui/core';
import { SessionService } from '../../../core/auth/session.service';
import { branchScopeFromToken } from '../../../core/data/branch-scope';

export interface OwingSnapshot {
  readonly filters: Readonly<Record<string, unknown>>;
  readonly query: GridQuery;
  /** The customer whose account was opened: the cursor goes back there. */
  readonly openedId: number | null;
}

/**
 * Keeps the list of who owes while an account is open, so someone phoning down the list comes back to their place. Memory
 * only, and for ONE client, user and branch, like PostedBillsState: another token never sees it.
 */
@Injectable({ providedIn: 'root' })
export class OwingState {
  private readonly session = inject(SessionService);
  private readonly scope = computed(() => branchScopeFromToken(this.session.accessToken()));
  private saved: { scope: string; snapshot: OwingSnapshot } | null = null;

  constructor() {
    effect(() => {
      const scope = this.scope();
      untracked(() => { if (this.saved && this.saved.scope !== scope) this.saved = null; });
    });
  }

  save(snapshot: OwingSnapshot): void {
    const scope = this.scope();
    this.saved = scope ? { scope, snapshot: structuredClone(snapshot) } : null;
  }

  restore(): OwingSnapshot | null {
    if (this.saved && this.saved.scope !== this.scope()) this.saved = null;
    return this.saved ? structuredClone(this.saved.snapshot) : null;
  }
}
