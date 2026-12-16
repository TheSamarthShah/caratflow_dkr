import { afterNextRender, ChangeDetectionStrategy, Component, computed, ElementRef, inject, input, viewChild } from '@angular/core';
import { DateAdapter } from '@angular/material/core';
import { MatDatepicker, MatDatepickerInput, MatDatepickerInputEvent } from '@angular/material/datepicker';
import { MatIcon } from '@angular/material/icon';
import { CfFieldContext, fromDateOnly, isValidDateOnly, isValidDateTimeOffset, toDateOnly } from '@cf/ui/core';
import { CfTextPipe } from '@cf/ui/text';
import { CfConfirmChip } from '../confirm-chip/confirm-chip';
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
  imports: [MatDatepicker, MatDatepickerInput, MatIcon, CfTextPipe, CfConfirmChip],
  templateUrl: './datetime-editor.html',
  styleUrl: './datetime-editor.scss',
  changeDetection: ChangeDetectionStrategy.OnPush,
})
export class CfDatetimeEditor {
  readonly ctx = input.required<CfFieldContext>();
  private readonly adapter = inject<DateAdapter<string>>(DateAdapter);
  private readonly dateInput = viewChild.required<ElementRef<HTMLInputElement>>('dateInput');

  protected readonly parts = computed(() => splitInstant(this.ctx().value()));

  constructor() {
    // Opened by typing in a grid cell: the typed text replaces the shown date. A datepicker input can't
    // bind half a date, so it goes into our own input once, after the first render.
    afterNextRender(() => {
      const text = this.ctx().start?.text;
      if (!text) return;
      this.dateInput().nativeElement.value = text;
      // Committed on blur, like typed text (onDateBlur).
    });
  }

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
