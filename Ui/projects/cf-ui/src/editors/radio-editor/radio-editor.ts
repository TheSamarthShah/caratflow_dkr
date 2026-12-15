import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { MatRadioButton, MatRadioChange, MatRadioGroup } from '@angular/material/radio';
import { CfFieldContext } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';
import { injectOptions } from '../options';

let nextId = 0;

/** 'radio'. Arrows pick an option (native radio behaviour); Enter moves to the next field. */
@Component({
  selector: 'cf-radio-editor',
  imports: [MatRadioGroup, MatRadioButton, CfTextPipe],
  templateUrl: './radio-editor.html',
  styleUrl: './radio-editor.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfRadioEditor {
  readonly ctx = input.required<CfFieldContext>();

  protected readonly options = injectOptions(this.ctx);
  protected readonly id = `cf-radio-${nextId++}`;

  protected onChange(event: MatRadioChange): void {
    this.ctx().set(event.value);
  }
}
