import { Decimal, formatNumber } from '@cf/ui/core';

/*
 * Pure number text helpers, in their own file ON PURPOSE: the formatters (loaded eagerly with the app)
 * need them, and importing them from number-editor.ts would drag the editor component, MatInput and
 * @angular/forms into the initial bundle even though the editor itself is lazy.
 */

/** Raw text for editing: no grouping, every stored decimal. */
export function rawNumberText(value: unknown): string {
  return value === null || value === undefined ? '' : String(value);
}

/** Display text: en-IN grouping, padded to the field's scale (or to the value's own decimals). */
export function formatNumberValue(value: unknown, scale: number | undefined): string {
  if (value === null || value === undefined || value === '') return '';
  const decimal = Decimal.from(value);
  if (!decimal) return String(value); // invalid text stays visible so its error makes sense
  return formatNumber(value, scale ?? decimal.fractionDigits());
}

