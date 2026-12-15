/**
 * Business dates (PostgreSQL DATE / C# DateOnly) live in state as 'YYYY-MM-DD' strings.
 *
 * NEVER use Date.toISOString() for these: it converts to UTC, so midnight IST
 * (UTC+05:30) becomes 18:30 of the PREVIOUS day and the saved date shifts back by 1.
 * Always read the local getFullYear / getMonth / getDate parts.
 */

const DATE_ONLY = /^(\d{4})-(\d{2})-(\d{2})$/;

export function isValidDateOnly(value: unknown): value is string {
  if (typeof value !== 'string') return false;
  const m = DATE_ONLY.exec(value);
  if (!m) return false;
  const [y, mo, d] = [Number(m[1]), Number(m[2]), Number(m[3])];
  const probe = new Date(y, mo - 1, d);
  // new Date(2026, 1, 30) silently rolls over to 2 March, so compare the parts back.
  return probe.getFullYear() === y && probe.getMonth() === mo - 1 && probe.getDate() === d;
}

/** Local Date → 'YYYY-MM-DD' (no timezone shift). */
export function toDateOnly(date: Date | null | undefined): string | null {
  if (!date || Number.isNaN(date.getTime())) return null;
  const mm = String(date.getMonth() + 1).padStart(2, '0');
  const dd = String(date.getDate()).padStart(2, '0');
  return `${date.getFullYear()}-${mm}-${dd}`;
}

/** 'YYYY-MM-DD' → local Date at midnight, for mat-datepicker. */
export function fromDateOnly(value: unknown): Date | null {
  if (!isValidDateOnly(value)) return null;
  const [y, m, d] = value.split('-').map(Number);
  return new Date(y, m - 1, d);
}

/** ISO 8601 timestamp WITH an offset (TIMESTAMPTZ), e.g. '2026-12-15T01:42:00+05:30' or '...Z'. */
export function isValidDateTimeOffset(value: unknown): boolean {
  return (
    typeof value === 'string' &&
    /^\d{4}-\d{2}-\d{2}T\d{2}:\d{2}(:\d{2}(\.\d{1,7})?)?(Z|[+-]\d{2}:\d{2})$/.test(value) &&
    !Number.isNaN(Date.parse(value))
  );
}
