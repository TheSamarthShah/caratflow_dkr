/**
 * Exact fixed-point decimal arithmetic for gold weights, purities and money.
 *
 * WHY: JS `number` is binary floating point, so 0.1 + 0.2 === 0.30000000000000004 and
 * 1.005 rounds to 1.00 instead of 1.01. Across a 40-line bill, those errors show up as
 * fine-gold mismatches against PostgreSQL NUMERIC.
 *
 * HOW: every value is stored as a `bigint` count of 10^-12 units (12 internal decimal places).
 * Addition and subtraction are exact. Multiplication and division round once, at the
 * 12th decimal, which is far below any business scale (weights use 3–4, money 2).
 *
 * `bigint` (ES2020) is an arbitrary-size integer: `10n`, `a * b`, and so on.
 * It cannot be mixed with `number` in arithmetic. You convert explicitly with BigInt(x) / Number(x).
 *
 * Rounding is HALF AWAY FROM ZERO (2.5 → 3, -2.5 → -3), matching PostgreSQL ROUND(numeric).
 * NOTE: C# Math.Round defaults to banker's rounding (2.5 → 2). On the backend always use
 * Math.Round(x, n, MidpointRounding.AwayFromZero), or client and server totals will differ by 1 paisa / 1 mg.
 */

const INTERNAL_SCALE = 12;
const FACTOR = 10n ** BigInt(INTERNAL_SCALE);

const NUMERIC_PATTERN = /^([+-])?(\d*)(?:\.(\d*))?(?:[eE]([+-]?\d+))?$/;

/** Integer division rounding half away from zero. */
function divRound(numerator: bigint, denominator: bigint): bigint {
  if (denominator === 0n) throw new RangeError('Division by zero');
  const negative = (numerator < 0n) !== (denominator < 0n);
  const n = numerator < 0n ? -numerator : numerator;
  const d = denominator < 0n ? -denominator : denominator;
  let q = n / d; // bigint division truncates toward zero
  if ((n % d) * 2n >= d) q += 1n;
  return negative ? -q : q;
}

function pow10(exp: number): bigint {
  return 10n ** BigInt(exp);
}

export class Decimal {
  static readonly ZERO = new Decimal(0n);
  static readonly ONE = new Decimal(FACTOR);

  /** Use Decimal.from(...) / Decimal.parse(...) instead. */
  private constructor(private readonly units: bigint) {}

  /** Converts number | string | bigint | Decimal. Returns null for empty or invalid input. */
  static from(value: unknown): Decimal | null {
    if (value instanceof Decimal) return value;
    if (typeof value === 'bigint') return new Decimal(value * FACTOR);
    if (typeof value === 'number') {
      if (!Number.isFinite(value)) return null;
      // String(0.1) === '0.1' (shortest round-trip form), i.e. what the user actually typed.
      return Decimal.parse(String(value));
    }
    if (typeof value === 'string') return Decimal.parse(value);
    return null;
  }

  /** Parses a plain decimal string ('12.345', '-0.5', '1e-3'). No grouping commas: see parseNumberInput. */
  static parse(text: string): Decimal | null {
    const match = NUMERIC_PATTERN.exec(text.trim());
    if (!match) return null;

    const [, signPart, intPart = '', fracPart = '', expPart] = match;
    if (intPart === '' && fracPart === '') return null;

    const digits = (intPart + fracPart).replace(/^0+(?=\d)/, '') || '0';
    const exponent = (expPart ? Number.parseInt(expPart, 10) : 0) - fracPart.length + INTERNAL_SCALE;

    let units = BigInt(digits);
    units = exponent >= 0 ? units * pow10(exponent) : divRound(units, pow10(-exponent));
    return new Decimal(signPart === '-' ? -units : units);
  }

  plus(other: Decimal): Decimal {
    return new Decimal(this.units + other.units);
  }

  minus(other: Decimal): Decimal {
    return new Decimal(this.units - other.units);
  }

  times(other: Decimal): Decimal {
    return new Decimal(divRound(this.units * other.units, FACTOR));
  }

  /** Returns null on division by zero. A missing purity should leave fine weight empty, not crash. */
  div(other: Decimal): Decimal | null {
    if (other.units === 0n) return null;
    return new Decimal(divRound(this.units * FACTOR, other.units));
  }

  neg(): Decimal {
    return new Decimal(-this.units);
  }

  abs(): Decimal {
    return this.units < 0n ? this.neg() : this;
  }

  /** -1 | 0 | 1 */
  compare(other: Decimal): number {
    return this.units < other.units ? -1 : this.units > other.units ? 1 : 0;
  }

  equals(other: Decimal): boolean {
    return this.units === other.units;
  }

  isZero(): boolean {
    return this.units === 0n;
  }

  /** Rounds to `scale` decimal places, half away from zero. */
  round(scale: number): Decimal {
    const s = Math.max(0, Math.min(INTERNAL_SCALE, Math.trunc(scale)));
    const step = pow10(INTERNAL_SCALE - s);
    return new Decimal(divRound(this.units, step) * step);
  }

  /** Number of significant fraction digits (trailing zeros ignored): 12.340 → 2. */
  fractionDigits(): number {
    let frac = (this.units < 0n ? -this.units : this.units) % FACTOR;
    if (frac === 0n) return 0;
    let digits = INTERNAL_SCALE;
    while (frac % 10n === 0n) {
      frac /= 10n;
      digits--;
    }
    return digits;
  }

  /** Number of digits before the decimal point (0.5 → 0, 123.4 → 3). Used for NUMERIC(p, s) checks. */
  integerDigits(): number {
    const int = (this.units < 0n ? -this.units : this.units) / FACTOR;
    return int === 0n ? 0 : int.toString().length;
  }

  /** Plain string, no exponent. With `scale`, the value is rounded and zero-padded to exactly that many decimals. */
  toString(scale?: number): string {
    const value = scale === undefined ? this : this.round(scale);
    const negative = value.units < 0n;
    const abs = negative ? -value.units : value.units;
    const int = (abs / FACTOR).toString();
    let frac = (abs % FACTOR).toString().padStart(INTERNAL_SCALE, '0');
    frac = scale === undefined ? frac.replace(/0+$/, '') : frac.slice(0, Math.max(0, scale));
    const sign = negative && (int !== '0' || /[1-9]/.test(frac)) ? '-' : '';
    return frac ? `${sign}${int}.${frac}` : `${sign}${int}`;
  }

  /**
   * Converts to a JS number for storage in form/grid state and JSON.
   * Safe after rounding to the business scale: JSON.stringify(9.162) emits "9.162",
   * which C# `decimal` parses exactly.
   */
  toNumber(): number {
    return Number(this.toString());
  }
}

/** Rounds a number-like value to `scale` decimals and returns a number (or null if not numeric). */
export function roundTo(value: unknown, scale: number): number | null {
  return Decimal.from(value)?.round(scale).toNumber() ?? null;
}

export type ParsedNumberInput =
  | { ok: true; value: number | null }
  | { ok: false };

/**
 * Parses what a user typed into a numeric field.
 * Accepts Indian/Western grouping ('1,23,456.78' / '123,456.78'), surrounding spaces,
 * the unicode minus sign and a trailing dot ('12.'). Empty input → { ok: true, value: null }.
 */
export function parseNumberInput(raw: unknown): ParsedNumberInput {
  if (raw === null || raw === undefined) return { ok: true, value: null };
  if (typeof raw === 'number') return Number.isFinite(raw) ? { ok: true, value: raw } : { ok: false };
  if (typeof raw !== 'string') return { ok: false };

  const cleaned = raw.trim().replace(/−/g, '-').replace(/[,\s]/g, '').replace(/\.$/, '');
  if (cleaned === '') return { ok: true, value: null };
  if (/[eE]/.test(cleaned)) return { ok: false }; // users never mean exponent notation at a counter

  const decimal = Decimal.parse(cleaned);
  return decimal ? { ok: true, value: decimal.toNumber() } : { ok: false };
}

const formatterCache = new Map<string, Intl.NumberFormat>();

/**
 * Formats for display with a fixed number of decimals.
 * Default locale en-IN gives lakh/crore grouping: 1234567.8 → "12,34,567.80".
 */
export function formatNumber(
  value: unknown,
  scale = 2,
  options: { grouping?: boolean; locale?: string } = {},
): string {
  const decimal = Decimal.from(value);
  if (!decimal) return '';
  const { grouping = true, locale = 'en-IN' } = options;
  const key = `${locale}|${scale}|${grouping}`;
  let formatter = formatterCache.get(key);
  if (!formatter) {
    formatter = new Intl.NumberFormat(locale, {
      minimumFractionDigits: scale,
      maximumFractionDigits: scale,
      useGrouping: grouping,
    });
    formatterCache.set(key, formatter);
  }
  // Round with Decimal first so Intl only formats an already-exact value (no binary rounding surprises).
  // Passing a numeric string keeps full precision (Intl.NumberFormat v3 accepts decimal strings).
  return formatter.format(decimal.toString(scale) as unknown as number);
}
