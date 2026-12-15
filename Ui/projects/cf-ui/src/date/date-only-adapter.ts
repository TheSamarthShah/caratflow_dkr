import { Injectable, Provider, inject } from '@angular/core';
import { DateAdapter, MAT_DATE_FORMATS, MAT_DATE_LOCALE, MatDateFormats } from '@angular/material/core';
import { fromDateOnly, isValidDateOnly, toDateOnly } from '@cf/ui/core';

/**
 * Material DateAdapter whose date type D is the business-date STRING 'YYYY-MM-DD'.
 *
 * Why a string and not Date: mat-datepicker then reads and emits exactly what the
 * FormEngine stores (PostgreSQL DATE / C# DateOnly). No Date object ever reaches
 * form state, so the IST-midnight → UTC "previous day" bug cannot happen.
 * Calendar math converts to a LOCAL Date via engine/date-only.ts and straight back.
 *
 * Users type and read dd/MM/yyyy. Accepted input (separators / - . or space):
 *   d/M/yyyy, d/M/yy, d/M (current year), ddMMyyyy, ddMMyy, and ISO yyyy-MM-dd (paste).
 * Impossible dates (31/02/2026) are INVALID, never rolled over to March.
 */

/** Sentinel for "the user typed something that is not a date". Must be truthy so
 *  mat-datepicker's parse validator can tell it apart from an empty field (null). */
export const INVALID_DATE_ONLY = 'invalid-date';

export const DISPLAY_DATE_FORMAT = 'dd/MM/yyyy';

export const CF_DATE_FORMATS: MatDateFormats = {
  parse: { dateInput: DISPLAY_DATE_FORMAT },
  display: {
    dateInput: DISPLAY_DATE_FORMAT,
    monthLabel: { month: 'short' },
    monthYearLabel: { year: 'numeric', month: 'short' },
    dateA11yLabel: { year: 'numeric', month: 'long', day: 'numeric' },
    monthYearA11yLabel: { year: 'numeric', month: 'long' },
  },
};

/** Two-digit years: 00–49 → 20yy, 50–99 → 19yy (same pivot as .NET's TwoDigitYearMax = 2049).
 *  Matters for customer birth/anniversary dates, which jewellers do record. */
const TWO_DIGIT_YEAR_PIVOT = 50;

const ISO = /^(\d{4})-(\d{1,2})-(\d{1,2})$/;
const SEPARATED = /^(\d{1,2})[/.\- ](\d{1,2})(?:[/.\- ](\d{2}|\d{4}))?$/;
const COMPACT = /^(\d{2})(\d{2})(\d{2}|\d{4})$/;

@Injectable()
export class DateOnlyAdapter extends DateAdapter<string, string> {
  constructor() {
    super();
    // MAT_DATE_LOCALE is typed {} by Material; we only ever provide a BCP-47 string.
    this.setLocale((inject(MAT_DATE_LOCALE, { optional: true }) as string | null) ?? 'en-IN');
  }

  // ---- reading parts (month is 0-based, as Material expects) ----
  getYear(date: string): number {
    return Number(date.slice(0, 4));
  }
  getMonth(date: string): number {
    return Number(date.slice(5, 7)) - 1;
  }
  getDate(date: string): number {
    return Number(date.slice(8, 10));
  }
  getDayOfWeek(date: string): number {
    return this.toLocal(date).getDay();
  }
  getNumDaysInMonth(date: string): number {
    // Day 0 of the next month = last day of this month.
    return new Date(this.getYear(date), this.getMonth(date) + 1, 0).getDate();
  }

  // ---- names (Intl, formatted in UTC so the host timezone can't shift the day) ----
  getMonthNames(style: 'long' | 'short' | 'narrow'): string[] {
    const fmt = new Intl.DateTimeFormat(this.locale, { month: style, timeZone: 'UTC' });
    return Array.from({ length: 12 }, (_, m) => fmt.format(Date.UTC(2017, m, 1)));
  }
  getDateNames(): string[] {
    return Array.from({ length: 31 }, (_, i) => String(i + 1));
  }
  getDayOfWeekNames(style: 'long' | 'short' | 'narrow'): string[] {
    const fmt = new Intl.DateTimeFormat(this.locale, { weekday: style, timeZone: 'UTC' });
    // 1 Jan 2017 was a Sunday, so index 0 = Sunday like Date.getDay().
    return Array.from({ length: 7 }, (_, i) => fmt.format(Date.UTC(2017, 0, 1 + i)));
  }
  getYearName(date: string): string {
    return String(this.getYear(date));
  }
  getFirstDayOfWeek(): number {
    return 0; // Sunday, as on Indian wall calendars.
  }

  // ---- construction ----
  createDate(year: number, month: number, date: number): string {
    const value = toDateOnly(new Date(year, month, date));
    if (!value || this.getYear(value) !== year || this.getMonth(value) !== month || this.getDate(value) !== date) {
      throw Error(`Invalid date ${year}-${month + 1}-${date}`);
    }
    return value;
  }
  today(): string {
    return toDateOnly(new Date())!;
  }
  clone(date: string): string {
    return date; // strings are immutable
  }
  invalid(): string {
    return INVALID_DATE_ONLY;
  }

  // ---- validity ----
  isDateInstance(obj: unknown): boolean {
    return typeof obj === 'string';
  }
  isValid(date: string): boolean {
    return isValidDateOnly(date);
  }

  /** Values bound INTO the datepicker (from FormEngine state). */
  override deserialize(value: unknown): string | null {
    if (value === null || value === undefined || value === '') return null;
    if (isValidDateOnly(value)) return value;
    // Defensive: a Date sneaking in is converted by LOCAL parts, never toISOString().
    if (value instanceof Date) return toDateOnly(value) ?? this.invalid();
    return this.invalid();
  }

  // ---- text ↔ value ----
  parse(value: unknown, _parseFormat?: unknown): string | null {
    if (value === null || value === undefined) return null;
    const text = String(value).trim();
    if (!text) return null;

    let d: number, m: number, y: number;
    let match: RegExpExecArray | null;
    if ((match = ISO.exec(text))) {
      [y, m, d] = [Number(match[1]), Number(match[2]), Number(match[3])];
    } else if ((match = SEPARATED.exec(text) ?? COMPACT.exec(text))) {
      d = Number(match[1]);
      m = Number(match[2]);
      y = match[3] === undefined ? new Date().getFullYear() : this.expandYear(match[3]);
    } else {
      return this.invalid();
    }

    const iso = `${String(y).padStart(4, '0')}-${String(m).padStart(2, '0')}-${String(d).padStart(2, '0')}`;
    return isValidDateOnly(iso) ? iso : this.invalid();
  }

  format(date: string, displayFormat: unknown): string {
    if (!this.isValid(date)) throw Error('DateOnlyAdapter: cannot format invalid date.');
    if (displayFormat === DISPLAY_DATE_FORMAT) {
      return `${date.slice(8, 10)}/${date.slice(5, 7)}/${date.slice(0, 4)}`;
    }
    // Calendar header labels etc. pass Intl options objects.
    const fmt = new Intl.DateTimeFormat(this.locale, { ...(displayFormat as Intl.DateTimeFormatOptions), timeZone: 'UTC' });
    return fmt.format(Date.UTC(this.getYear(date), this.getMonth(date), this.getDate(date)));
  }

  toIso8601(date: string): string {
    return date; // already ISO 8601 calendar date
  }

  // ---- arithmetic (via local Date parts; DST can't bite because no time component is kept) ----
  addCalendarYears(date: string, years: number): string {
    return this.addCalendarMonths(date, years * 12);
  }
  addCalendarMonths(date: string, months: number): string {
    const y = this.getYear(date);
    const target = this.getMonth(date) + months;
    const firstOfTarget = new Date(y, target, 1);
    // 31 Jan + 1 month → 28/29 Feb, not 3 March: clamp to the target month's length.
    const lastDay = new Date(firstOfTarget.getFullYear(), firstOfTarget.getMonth() + 1, 0).getDate();
    return toDateOnly(new Date(firstOfTarget.getFullYear(), firstOfTarget.getMonth(), Math.min(this.getDate(date), lastDay)))!;
  }
  addCalendarDays(date: string, days: number): string {
    return toDateOnly(new Date(this.getYear(date), this.getMonth(date), this.getDate(date) + days))!;
  }

  private toLocal(date: string): Date {
    return fromDateOnly(date)!;
  }

  private expandYear(raw: string): number {
    const n = Number(raw);
    if (raw.length === 4) return n;
    return n < TWO_DIGIT_YEAR_PIVOT ? 2000 + n : 1900 + n;
  }
}

/** Register once in app.config.ts: every mat-datepicker in the app then speaks 'YYYY-MM-DD'. */
export function provideDateOnlyAdapter(): Provider[] {
  return [
    { provide: MAT_DATE_LOCALE, useValue: 'en-IN' },
    { provide: DateAdapter, useClass: DateOnlyAdapter },
    { provide: MAT_DATE_FORMATS, useValue: CF_DATE_FORMATS },
  ];
}
