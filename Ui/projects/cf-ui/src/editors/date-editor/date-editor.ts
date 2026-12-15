import { ChangeDetectionStrategy, Component, inject, input, linkedSignal, signal } from '@angular/core';
import { DateAdapter } from '@angular/material/core';
import { MatDatepicker, MatDatepickerInput, MatDatepickerInputEvent, MatDatepickerToggle } from '@angular/material/datepicker';
import { MatError, MatFormField, MatHint, MatLabel, MatSuffix } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { CfFieldContext, isValidDateOnly } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';
import { CfFieldErrorState } from '../field-error-state.directive';

/**
 * Reads typed text through the DateOnlyAdapter: 'YYYY-MM-DD' when valid, null when empty,
 * or the raw text when it is not a date (so validation shows FIELD_INVALID_DATE instead of
 * the field silently clearing, which is what mat-datepicker alone would do).
 */
export function readTypedDate(adapter: DateAdapter<string>, text: string): string | null {
  const parsed = adapter.parse(text, null);
  if (parsed === null) return null;
  return adapter.isValid(parsed) ? parsed : text.trim();
}

/**
 * 'date': mat-datepicker over business-date STRINGS (needs provideDateOnlyAdapter, included in provideCfBuiltIns).
 * Typing dd/MM/yyyy commits as soon as it parses, so a save shortcut pressed inside the field sees it.
 */
@Component({
  selector: 'cf-date-editor',
  imports: [
    MatFormField, MatLabel, MatHint, MatError, MatSuffix, MatInput,
    MatDatepicker, MatDatepickerInput, MatDatepickerToggle, CfTextPipe, CfFieldErrorState,
  ],
  templateUrl: './date-editor.html',
  styleUrl: './date-editor.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfDateEditor {
  readonly ctx = input.required<CfFieldContext>();
  private readonly adapter = inject<DateAdapter<string>>(DateAdapter);
  protected readonly focused = signal(false);

  /**
   * What the datepicker shows. Frozen while focused (re-binding would re-format the text under
   * the cursor); otherwise the stored date, or the last valid one while the stored value is
   * invalid text, so the user's text stays on screen next to its error.
   */
  protected readonly pickerValue = linkedSignal<{ value: unknown; focused: boolean }, string | null>({
    source: () => ({ value: this.ctx().value(), focused: this.focused() }),
    computation: ({ value, focused }, previous) => {
      if (focused && previous) return previous.value;
      if (value === null || value === undefined || value === '') return null;
      return isValidDateOnly(value) ? value : (previous?.value ?? null);
    },
  });

  protected onInput(event: Event): void {
    const value = readTypedDate(this.adapter, (event.target as HTMLInputElement).value);
    if (value === null || isValidDateOnly(value)) this.ctx().set(value); // invalid text waits for blur
  }

  protected onPicked(event: MatDatepickerInputEvent<string>): void {
    if (event.value && this.adapter.isValid(event.value)) this.ctx().set(event.value);
  }

  protected onBlur(event: FocusEvent): void {
    this.ctx().set(readTypedDate(this.adapter, (event.target as HTMLInputElement).value));
    this.focused.set(false);
    this.ctx().touch();
  }
}
