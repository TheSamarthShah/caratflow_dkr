import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { MatOption } from '@angular/material/core';
import { MatError, MatFormField, MatHint, MatLabel } from '@angular/material/form-field';
import { MatSelect, MatSelectChange } from '@angular/material/select';
import { CfFieldContext, storageOf } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';
import { CfFieldErrorState } from '../field-error-state.directive';
import { injectOptions } from '../options';

/**
 * 'select' and 'multiselect'. Options are static or loaded from a named source.
 * Keyboard (cf-form): Enter on a CLOSED select moves to the next field; Alt+↓ (or click) opens it;
 * arrows on a closed single select change the value in place.
 */
@Component({
  selector: 'cf-select-editor',
  imports: [MatFormField, MatLabel, MatHint, MatError, MatSelect, MatOption, CfTextPipe, CfFieldErrorState],
  templateUrl: './select-editor.html',
  styleUrl: './select-editor.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfSelectEditor {
  readonly ctx = input.required<CfFieldContext>();

  protected readonly options = injectOptions(this.ctx);
  protected readonly multiple = computed(() => storageOf(this.ctx().def) === 'array');
  protected readonly selected = computed(() => {
    const v = this.ctx().value();
    return this.multiple() ? (Array.isArray(v) ? v : []) : (v ?? null);
  });

  protected onChange(event: MatSelectChange): void {
    this.ctx().set(event.value);
  }

  protected onOpenedChange(open: boolean): void {
    if (!open) this.ctx().touch();
  }
}
