import { TestBed } from '@angular/core/testing';
import { DateAdapter } from '@angular/material/core';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { CF_DATE_FORMATS, DateOnlyAdapter, INVALID_DATE_ONLY, provideDateOnlyAdapter } from './date-only-adapter';

describe('DateOnlyAdapter', () => {
  let adapter: DateOnlyAdapter;
  const fmt = CF_DATE_FORMATS.display.dateInput;

  beforeEach(() => {
    TestBed.configureTestingModule({ providers: provideDateOnlyAdapter() });
    adapter = TestBed.inject(DateAdapter) as DateOnlyAdapter;
  });

  afterEach(() => vi.useRealTimers());

  describe('parse (what the user types)', () => {
    it.each([
      ['15/12/2026', '2026-12-15'],
      ['5/1/2026', '2026-01-05'],
      ['05-01-2026', '2026-01-05'],
      ['05.01.2026', '2026-01-05'],
      ['15122026', '2026-12-15'], // fast counter entry, no separators
      ['151226', '2026-12-15'],
      ['15/12/26', '2026-12-15'],
      ['15/08/75', '1975-08-15'], // customer birthday: 2-digit year above pivot → 19xx
      ['2026-12-15', '2026-12-15'], // pasted ISO
      ['  15/12/2026  ', '2026-12-15'],
    ])('%s → %s', (typed, stored) => {
      expect(adapter.parse(typed, fmt)).toBe(stored);
    });

    it('reads dd/MM, not the US MM/dd', () => {
      expect(adapter.parse('03/04/2026', fmt)).toBe('2026-04-03');
    });

    it('d/M without a year uses the current year', () => {
      vi.useFakeTimers({ toFake: ['Date'] });
      vi.setSystemTime(new Date(2026, 11, 15, 10, 0));
      expect(adapter.parse('1/4', fmt)).toBe('2026-04-01');
    });

    it('empty input is null (cleared), not invalid', () => {
      expect(adapter.parse('', fmt)).toBeNull();
      expect(adapter.parse('   ', fmt)).toBeNull();
      expect(adapter.parse(null, fmt)).toBeNull();
    });

    it.each(['31/02/2026', '29/02/2027', '00/01/2026', '12/13/2026', 'abc', '1/2/3/4', '2026-02-30'])(
      'rejects %s as invalid instead of rolling over',
      (typed) => {
        const value = adapter.parse(typed, fmt);
        expect(value).toBe(INVALID_DATE_ONLY);
        expect(adapter.isValid(value!)).toBe(false);
      },
    );

    it('accepts 29 Feb in a leap year', () => {
      expect(adapter.parse('29/02/2028', fmt)).toBe('2028-02-29');
    });
  });

  describe('format (what the user reads)', () => {
    it('shows dd/MM/yyyy', () => {
      expect(adapter.format('2026-01-05', fmt)).toBe('05/01/2026');
    });

    it('formats calendar labels with Intl without shifting the day', () => {
      expect(adapter.format('2026-01-01', CF_DATE_FORMATS.display.monthYearLabel)).toMatch(/Jan.*2026/);
      expect(adapter.format('2026-12-31', CF_DATE_FORMATS.display.dateA11yLabel)).toMatch(/31 December 2026/);
    });
  });

  describe('IST midnight safety', () => {
    it('today() uses local date parts: 00:30 IST on 16 Dec is still 16 Dec (toISOString would say 15th)', () => {
      vi.useFakeTimers({ toFake: ['Date'] });
      vi.setSystemTime(new Date(2026, 11, 16, 0, 30));
      expect(adapter.today()).toBe('2026-12-16');
    });

    it('deserialize keeps valid strings and converts a stray Date by local parts', () => {
      expect(adapter.deserialize('2026-12-15')).toBe('2026-12-15');
      expect(adapter.deserialize(new Date(2026, 11, 16, 0, 0))).toBe('2026-12-16');
      expect(adapter.deserialize('')).toBeNull();
      expect(adapter.deserialize('15/12/2026')).toBe(INVALID_DATE_ONLY);
    });

    it('toIso8601 is the stored value itself', () => {
      expect(adapter.toIso8601('2026-12-15')).toBe('2026-12-15');
    });
  });

  describe('calendar math', () => {
    it('reads parts with a 0-based month', () => {
      expect([adapter.getYear('2026-12-15'), adapter.getMonth('2026-12-15'), adapter.getDate('2026-12-15')]).toEqual([2026, 11, 15]);
      expect(adapter.getDayOfWeek('2026-12-15')).toBe(2); // Tuesday
      expect(adapter.getNumDaysInMonth('2028-02-10')).toBe(29);
    });

    it('createDate builds strings and refuses overflow', () => {
      expect(adapter.createDate(2026, 0, 5)).toBe('2026-01-05');
      expect(() => adapter.createDate(2026, 1, 30)).toThrow();
    });

    it('adds months clamping to month end (31 Jan + 1 month = 28 Feb)', () => {
      expect(adapter.addCalendarMonths('2026-01-31', 1)).toBe('2026-02-28');
      expect(adapter.addCalendarMonths('2026-03-31', -1)).toBe('2026-02-28');
      expect(adapter.addCalendarMonths('2026-12-15', 1)).toBe('2027-01-15');
      expect(adapter.addCalendarYears('2028-02-29', 1)).toBe('2029-02-28');
    });

    it('adds days across month and year boundaries', () => {
      expect(adapter.addCalendarDays('2026-12-31', 1)).toBe('2027-01-01');
      expect(adapter.addCalendarDays('2026-03-01', -1)).toBe('2026-02-28');
    });

    it('compares and clamps through the base class helpers', () => {
      expect(adapter.compareDate('2026-04-01', '2026-03-31')).toBeGreaterThan(0);
      expect(adapter.sameDate('2026-04-01', '2026-04-01')).toBe(true);
      expect(adapter.clampDate('2026-03-01', '2026-04-01', '2027-03-31')).toBe('2026-04-01'); // fiscal-year bounds
    });

    it('has Sunday-first week and English month names', () => {
      expect(adapter.getFirstDayOfWeek()).toBe(0);
      expect(adapter.getDayOfWeekNames('short')[0]).toMatch(/^Sun/);
      expect(adapter.getMonthNames('long')[11]).toBe('December');
    });
  });
});
