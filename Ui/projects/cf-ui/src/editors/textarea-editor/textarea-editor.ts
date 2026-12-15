import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { MatError, MatFormField, MatHint, MatLabel } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { CfFieldContext } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';
import { CfFieldErrorState } from '../field-error-state.directive';

/** 'textarea'. Enter types a new line here (cf-form leaves it alone); Tab leaves the field. */
@Component({
  selector: 'cf-textarea-editor',
  imports: [MatFormField, MatLabel, MatHint, MatError, MatInput, CfTextPipe, CfFieldErrorState],
  templateUrl: './textarea-editor.html',
  styleUrl: './textarea-editor.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfTextareaEditor {
  readonly ctx = input.required<CfFieldContext>();

  protected readonly text = computed(() => {
    const v = this.ctx().value();
    return v === null || v === undefined ? '' : String(v);
  });

  protected onInput(event: Event): void {
    this.ctx().set((event.target as HTMLTextAreaElement).value);
  }
}
