import { ChangeDetectionStrategy, Component, input } from '@angular/core';
import { CfFieldContext, valuesEqual } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';
import { injectOptions, startWithOption } from '../options';

let nextId = 0;

/** 'radio' as a segmented control (2–4 options). Arrows pick an option (native radio behaviour); Enter moves on. */
@Component({
  selector: 'cf-radio-editor',
  imports: [CfTextPipe],
  templateUrl: './radio-editor.html',
  styleUrl: './radio-editor.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfRadioEditor {
  readonly ctx = input.required<CfFieldContext>();

  protected readonly options = injectOptions(this.ctx);
  /** One radio group per editor instance (native radios group by name). */
  protected readonly name = `cf-radio-${nextId++}`;

  constructor() {
    startWithOption(this.ctx, this.options); // opened by typing in a grid cell
  }

  protected isOn(code: unknown): boolean {
    return valuesEqual(this.ctx().value(), code);
  }
}
