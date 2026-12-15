import { Decimal } from './decimal';

/** null, undefined, '', whitespace-only strings and empty arrays all count as "no value". */
export function isEmptyValue(value: unknown): boolean {
  if (value === null || value === undefined) return true;
  if (typeof value === 'string') return value.trim() === '';
  if (Array.isArray(value)) return value.length === 0;
  return false;
}

/**
 * Business equality, used for dirty tracking.
 * - all "empty" values are equal (null vs '' must not mark a field as modified)
 * - 10 and '10.00' are equal (numbers compared as exact decimals)
 * - arrays (checkbox-group) compare as sets
 */
export function valuesEqual(a: unknown, b: unknown): boolean {
  if (Object.is(a, b)) return true;
  const aEmpty = isEmptyValue(a);
  const bEmpty = isEmptyValue(b);
  if (aEmpty || bEmpty) return aEmpty && bEmpty;

  if (Array.isArray(a) && Array.isArray(b)) {
    if (a.length !== b.length) return false;
    const rest = [...b];
    return a.every((item) => {
      const i = rest.findIndex((x) => valuesEqual(item, x));
      return i >= 0 && rest.splice(i, 1).length === 1;
    });
  }

  if (typeof a === 'number' || typeof b === 'number') {
    const da = Decimal.from(a);
    const db = Decimal.from(b);
    return !!da && !!db && da.equals(db);
  }

  if (typeof a === 'object' || typeof b === 'object') return false;
  return String(a) === String(b);
}

/** Loose match used by rule conditions (in / notIn) ('1' matches 1, 'true' matches true). */
export function matchesCompareValue(value: unknown, compareValue: unknown): boolean {
  if (Array.isArray(compareValue)) return compareValue.some((cv) => matchesCompareValue(value, cv));
  if (isEmptyValue(value) || isEmptyValue(compareValue)) {
    return isEmptyValue(value) && isEmptyValue(compareValue);
  }
  return String(value) === String(compareValue);
}
