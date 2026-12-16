import {
  afterNextRender, ChangeDetectionStrategy, Component, ElementRef, inject, input, linkedSignal, signal, viewChild,
} from '@angular/core';
import { DateAdapter } from '@angular/material/core';
import { MatDatepicker, MatDatepickerInput, MatDatepickerInputEvent } from '@angular/material/datepicker';
import { MatIcon } from '@angular/material/icon';
import { CfFieldContext, isValidDateOnly } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';
import { CfConfirmChip } from '../confirm-chip/confirm-chip';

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
 * Material keeps only the calendar popup: the input is a plain .cf-input, opened by the calendar button or Alt+↓.
 */
@Component({
  selector: 'cf-date-editor',
  imports: [MatDatepicker, MatDatepickerInput, MatIcon, CfTextPipe, CfConfirmChip],
  templateUrl: './date-editor.html',
  styleUrl: './date-editor.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfDateEditor {
  readonly ctx = input.required<CfFieldContext>();
  private readonly adapter = inject<DateAdapter<string>>(DateAdapter);
  protected readonly focused = signal(false);
  private readonly dateInput = viewChild.required<ElementRef<HTMLInputElement>>('dateInput');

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

  constructor() {
    // Opened by typing in a grid cell: the typed text replaces the shown date. A datepicker input can't
    // bind half a date, so it goes into our own input once, after the first render.
    afterNextRender(() => {
      const text = this.ctx().start?.text;
      if (!text) return;
      this.dateInput().nativeElement.value = text;
      this.applyTyped(text);
    });
  }

  protected onInput(event: Event): void {
    this.applyTyped((event.target as HTMLInputElement).value);
  }

  private applyTyped(text: string): void {
    const value = readTypedDate(this.adapter, text);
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
