import { inject, Injectable } from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { firstValueFrom } from 'rxjs';
import { CfConfirmData, CfConfirmDialog } from './confirm-dialog/cf-confirm-dialog';

/** A routed component that can hold unsaved work (cf-screen-host, or any hand-built screen). */
export interface CfDirtyAware {
  hasUnsavedChanges(): boolean;
}

/** Opens the confirm dialog. One place, so every "discard changes?" question looks and behaves the same. */
@Injectable({ providedIn: 'root' })
export class CfConfirm {
  private readonly dialog = inject(MatDialog);
  private readonly actions = inject(ScreenActionRegistry);

  async ask(data: CfConfirmData): Promise<boolean> {
    // A modal, EMPTY action scope hides the screen's shortcuts while the dialog is open:
    // Ctrl+S must not save the record behind a "discard changes?" question.
    const unregister = this.actions.register([], { modal: true });
    try {
      const ref = this.dialog.open<CfConfirmDialog, CfConfirmData, boolean>(CfConfirmDialog, {
        data,
        role: 'alertdialog',
        // The container carries the dialog role; point its label and description at our ids.
        ariaLabelledBy: 'cf-confirm-title',
        ariaDescribedBy: data.message ? 'cf-confirm-message' : null,
        restoreFocus: true,
      });
      // firstValueFrom: turns the one-shot afterClosed() Observable into a Promise (no RxJS state kept).
      return (await firstValueFrom(ref.afterClosed())) === true;
    } finally {
      unregister();
    }
  }

  /** The standard question before unsaved work is thrown away. */
  discardChanges(): Promise<boolean> {
    return this.ask({
      title: 'CF_DISCARD_TITLE',
      message: 'CF_DISCARD_MESSAGE',
      confirm: 'CF_DISCARD_CONFIRM',
      cancel: 'CF_DISCARD_CANCEL',
      danger: true,
    });
  }
}

/**
 * Functional `canDeactivate` guard. It has the shape of the router's CanDeactivateFn (extra arguments
 * are ignored), without importing @angular/router into the library:
 *   { path: 's/:screenId', component: CfScreenHost, canDeactivate: [cfUnsavedChangesGuard] }
 * Guards run in an injection context, so inject() works here.
 */
export function cfUnsavedChangesGuard(component: CfDirtyAware | null): boolean | Promise<boolean> {
  if (!component?.hasUnsavedChanges()) return true;
  return inject(CfConfirm).discardChanges();
}
