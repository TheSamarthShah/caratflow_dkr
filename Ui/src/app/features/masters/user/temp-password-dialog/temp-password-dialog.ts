import { ChangeDetectionStrategy, Component, inject, signal } from '@angular/core';
import { MAT_DIALOG_DATA, MatDialogClose } from '@angular/material/dialog';
import { MatIcon } from '@angular/material/icon';
import { MsgPipe } from '../../../../shared/pipes/msg.pipe';

export interface TempPasswordData {
  /** 'created': the first password of a user just added; 'reset': from "Reset password". */
  kind: 'created' | 'reset';
  name: string;
  login: string;
  password: string;
}

/**
 * Shows a temporary password ONCE (the server keeps only its hash). Hidden until "Show" (a billing counter has
 * people around it); "Copy" works either way. Only "Done" closes it (disableClose: Esc and a click outside do
 * nothing), so a stray key never loses it before it was written down or copied.
 */
@Component({
  selector: 'app-temp-password-dialog',
  imports: [MatDialogClose, MatIcon, MsgPipe],
  templateUrl: './temp-password-dialog.html',
  styleUrl: './temp-password-dialog.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class TempPasswordDialog {
  protected readonly data = inject<TempPasswordData>(MAT_DIALOG_DATA);
  protected readonly visible = signal(false);
  protected readonly copied = signal(false);
  /** Same length as the password, so hiding it does not make the box jump. */
  protected readonly mask = '•'.repeat(this.data.password.length);

  protected async copy(): Promise<void> {
    try {
      await navigator.clipboard.writeText(this.data.password);
      this.copied.set(true);
    } catch {
      /* clipboard blocked (no HTTPS, no permission): "Show" and copy it by hand */
      this.visible.set(true);
    }
  }
}
