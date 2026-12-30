import { computed, effect, inject, Injectable, untracked } from '@angular/core';
import { GridQuery } from '@cf/ui/core';
import { SessionService } from '../../core/auth/session.service';
import { branchScopeFromToken } from '../../core/data/branch-scope';

export type SupplierListName = 'due' | 'payments' | 'returns';
export interface SupplierListSnapshot {
  readonly filters: Readonly<Record<string, unknown>>;
  readonly query: GridQuery | null;
  /** The row that was opened: the cursor goes back there. */
  readonly openedId: number | null;
}

/**
 * Keeps the due list, the payments and the returns while something of them is open, so Back comes to the same place; the evening summary's links
 * hand their days over the same way. Memory only, and for ONE client, user and branch, like OwingState.
 */
@Injectable({ providedIn: 'root' })
export class SupplierListsState {
  private readonly session = inject(SessionService);
  private readonly scope = computed(() => branchScopeFromToken(this.session.accessToken()));
  private readonly saved = new Map<SupplierListName, { scope: string; snapshot: SupplierListSnapshot }>();

  constructor() {
    effect(() => {
      const scope = this.scope();
      untracked(() => { for (const [list, s] of this.saved) if (s.scope !== scope) this.saved.delete(list); });
    });
  }

  save(list: SupplierListName, snapshot: SupplierListSnapshot): void {
    const scope = this.scope();
    if (scope) this.saved.set(list, { scope, snapshot: structuredClone(snapshot) });
    else this.saved.delete(list);
  }

  restore(list: SupplierListName): SupplierListSnapshot | null {
    const saved = this.saved.get(list);
    return saved && saved.scope === this.scope() ? structuredClone(saved.snapshot) : null;
  }
}
