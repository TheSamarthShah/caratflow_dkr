import { inject, Injectable } from '@angular/core';
import { MatDialog } from '@angular/material/dialog';
import { ScreenActionRegistry } from '@cf/ui/actions';
import { firstValueFrom } from 'rxjs';
import type { TempPasswordData } from './temp-password-dialog';

/**
 * Shows a temporary password ONCE and resolves when the user closed the dialog. Used after adding a user
 * (the first password) and by "Reset password", so both look and behave the same.
 */
@Injectable({ providedIn: 'root' })
export class TempPasswordPresenter {
  private readonly dialog = inject(MatDialog);
  private readonly actions = inject(ScreenActionRegistry);

  async show(data: TempPasswordData): Promise<void> {
    // Dynamic import: the dialog is its own lazy chunk, so the first page does not carry it.
    // `import type` above is erased at build time and adds no code.
    const { TempPasswordDialog } = await import('./temp-password-dialog');
    // A modal, empty action scope: the screen's shortcuts (Ctrl+S…) do nothing while the password is shown.
    const unregister = this.actions.register([], { modal: true });
    try {
      const ref = this.dialog.open(TempPasswordDialog, {
        data, role: 'alertdialog', disableClose: true, restoreFocus: true,
        ariaLabelledBy: 'temp-password-title', ariaDescribedBy: 'temp-password-text',
      });
      await firstValueFrom(ref.afterClosed());
    } finally {
      unregister();
    }
  }
}
