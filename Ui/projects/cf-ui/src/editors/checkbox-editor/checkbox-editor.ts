import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { CfFieldContext } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';

/** 'checkbox'. Space toggles; Enter moves to the next field. The label sits above (cf-form). */
@Component({
  selector: 'cf-checkbox-editor',
  imports: [MatIcon, CfTextPipe],
  templateUrl: './checkbox-editor.html',
  styleUrl: './checkbox-editor.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfCheckboxEditor {
  readonly ctx = input.required<CfFieldContext>();

  protected onChange(event: Event): void {
    this.ctx().set((event.target as HTMLInputElement).checked);
  }
}
