import { ChangeDetectionStrategy, Component, computed, input } from '@angular/core';
import { MatError, MatFormField, MatHint, MatLabel } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { CfFieldContext } from '@cf/ui/core';
import { CfFieldErrorState } from '@cf/ui/editors';
import { MsgPipe } from '../../pipes/msg.pipe';
import { cleanHuid, HUID_LENGTH } from './huid.validator';

/**
 * A domain editor registered by the APP (cf-ui.providers.ts) under the field type 'huid'.
 * It follows the same contract as the built-in editors: one `ctx` input, writes go through ctx.set().
 */
@Component({
  selector: 'app-huid-editor',
  imports: [MatFormField, MatLabel, MatHint, MatError, MatInput, MsgPipe, CfFieldErrorState],
  templateUrl: './huid-editor.html',
  styleUrl: './huid-editor.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class HuidEditor {
  readonly ctx = input.required<CfFieldContext>();

  protected readonly maxLength = HUID_LENGTH;
  protected readonly text = computed(() => {
    const v = this.ctx().value();
    return v === null || v === undefined ? '' : String(v);
  });

  protected onInput(event: Event): void {
    const el = event.target as HTMLInputElement;
    const clean = cleanHuid(el.value);
    // If only a stripped character was typed, the value signal doesn't change and the
    // [value] binding would not repaint: write the cleaned text back to the input ourselves.
    if (el.value !== clean) el.value = clean;
    this.ctx().set(clean === '' ? null : clean);
  }
}
