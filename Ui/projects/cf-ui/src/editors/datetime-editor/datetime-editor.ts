import { ChangeDetectionStrategy, Component, computed, inject, input } from '@angular/core';
import { DateAdapter } from '@angular/material/core';
import { MatDatepicker, MatDatepickerInput, MatDatepickerInputEvent, MatDatepickerToggle } from '@angular/material/datepicker';
import { MatError, MatFormField, MatHint, MatLabel, MatSuffix } from '@angular/material/form-field';
import { MatInput } from '@angular/material/input';
import { CfFieldContext, fromDateOnly, isValidDateOnly, isValidDateTimeOffset, toDateOnly } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';
import { CfFieldErrorState } from '../field-error-state.directive';
import { readTypedDate } from '../date-editor/date-editor';

const TIME = /^([01]\d|2[0-3]):([0-5]\d)$/;

/** Local date + 'HH:mm' parts of an ISO timestamp (shown in the browser's time zone, IST at the counter). */
function splitInstant(value: unknown): { date: string | null; time: string } {
  if (!isValidDateTimeOffset(value)) return { date: null, time: '' };
  const d = new Date(value as string);
  const hh = String(d.getHours()).padStart(2, '0');
  const mm = String(d.getMinutes()).padStart(2, '0');
  return { date: toDateOnly(d), time: `${hh}:${mm}` };
}

/**
 * 'datetime' (TIMESTAMPTZ): a date field and a time field side by side. Enter moves date → time → next field.
 * Writes a local Date; the engine stores it as an ISO instant (correct for a timestamp, unlike a business date).
 */
@Component({
  selector: 'cf-datetime-editor',
  imports: [
    MatFormField, MatLabel, MatHint, MatError, MatSuffix, MatInput,
    MatDatepicker, MatDatepickerInput, MatDatepickerToggle, CfTextPipe, CfFieldErrorState,
  ],
  templateUrl: './datetime-editor.html',
  styleUrl: './datetime-editor.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfDatetimeEditor {
  readonly ctx = input.required<CfFieldContext>();
  private readonly adapter = inject<DateAdapter<string>>(DateAdapter);

  protected readonly parts = computed(() => splitInstant(this.ctx().value()));

  protected onDatePicked(event: MatDatepickerInputEvent<string>): void {
    if (event.value && this.adapter.isValid(event.value)) this.write(event.value, this.parts().time);
  }

  protected onDateBlur(event: FocusEvent): void {
    const date = readTypedDate(this.adapter, (event.target as HTMLInputElement).value);
    if (date === null || isValidDateOnly(date)) this.write(date, this.parts().time);
    else this.ctx().set(date); // invalid text → FIELD_INVALID_DATETIME, not a silent clear
    this.ctx().touch();
  }

  protected onTimeChange(event: Event): void {
    this.write(this.parts().date, (event.target as HTMLInputElement).value);
  }

  /** A date without a time means midnight; no date means no value. */
  private write(date: string | null, time: string): void {
    const day = fromDateOnly(date);
    if (!day) {
      this.ctx().set(null);
      return;
    }
    const match = TIME.exec(time);
    day.setHours(match ? Number(match[1]) : 0, match ? Number(match[2]) : 0, 0, 0);
    this.ctx().set(day);
  }
}
