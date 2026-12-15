import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { MatCheckbox, MatCheckboxChange } from '@angular/material/checkbox';
import { CfFieldContext } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';

let nextId = 0;

/** 'checkbox'. Space toggles; Enter moves to the next field. */
@Component({
  selector: 'cf-checkbox-editor',
  imports: [MatCheckbox, CfTextPipe],
  templateUrl: './checkbox-editor.html',
  styleUrl: './checkbox-editor.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfCheckboxEditor {
  readonly ctx = input.required<CfFieldContext>();
  protected readonly id = `cf-checkbox-${nextId++}`;

  protected onChange(event: MatCheckboxChange): void {
    this.ctx().set(event.checked);
  }
}
