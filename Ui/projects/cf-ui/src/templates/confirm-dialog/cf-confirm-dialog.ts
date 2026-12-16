import { ChangeDetectionStrategy, Component, inject } from '@angular/core';
import { MAT_DIALOG_DATA, MatDialogClose } from '@angular/material/dialog';
import { CfTextPipe } from '@cf/ui/text';

export interface CfConfirmData {
  /** Text keys. */
  title: string;
  message?: string;
  confirm: string;
  cancel: string;
  /** Red confirm button (losing work). */
  danger?: boolean;
}

/**
 * Small yes/no dialog. The SAFE answer (cancel, keep my work) has the initial focus, so an Enter
 * typed out of habit never throws edits away. Esc also cancels (Material closes with undefined).
 */
@Component({
  selector: 'cf-confirm-dialog',
  imports: [MatDialogClose, CfTextPipe],
  templateUrl: './cf-confirm-dialog.html',
  styleUrl: './cf-confirm-dialog.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfConfirmDialog {
  protected readonly data = inject<CfConfirmData>(MAT_DIALOG_DATA);
}
