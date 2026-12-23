import { FieldDef } from '../models/field';
import { isValidDateOnly, isValidDateTimeOffset } from './date-only';
import { Decimal } from './decimal';
import { isOptionField, staticOptions, storageOf } from './normalize';
import { isEmptyValue } from './values';

/**
 * Message codes for built-in client-side validation. They resolve through CF_TEXT_RESOLVER,
 * so the text comes from the app (DB-driven, translated).
 */
export const ValidationCodes = {
  required: 'FIELD_REQUIRED',
  maxLength: 'FIELD_MAX_LENGTH',
  minValue: 'FIELD_MIN_VALUE',
  maxValue: 'FIELD_MAX_VALUE',
  invalidNumber: 'FIELD_INVALID_NUMBER',
  scaleExceeded: 'FIELD_SCALE_EXCEEDED',
  precisionExceeded: 'FIELD_PRECISION_EXCEEDED',
  invalidDate: 'FIELD_INVALID_DATE',
  invalidDateTime: 'FIELD_INVALID_DATETIME',
  invalidTime: 'FIELD_INVALID_TIME',
  invalidOption: 'FIELD_INVALID_OPTION',
  /** Reported by cf-lookup (setError) for typed text that matched nothing. */
  lookupNotFound: 'LOOKUP_NOT_FOUND',
  /** cf-lookup: typed text with matches but none certain (several, or one partial after a click elsewhere). */
  lookupChoose: 'LOOKUP_CHOOSE',
  /** cf-lookup: the search got no answer (offline, server error). Never shown as "no match". */
  lookupNoAnswer: 'LOOKUP_NO_ANSWER',
} as const;

export interface ValidationError {
  /** A ValidationCodes value, or the code a named validator returns (e.g. 'GSTIN_INVALID'). */
  code: string;
  params?: Record<string, unknown>;
}

/** A named validator from the registry. Runs only on a non-empty value that passed the built-in checks. */
export type CfValidator = (value: unknown, def: FieldDef) => ValidationError | null;
export type ValidatorMap = Readonly<Record<string, CfValidator>>;

const TIME = /^([01]\d|2[0-3]):[0-5]\d(:[0-5]\d)?$/;

/**
 * Validates one value against its field definition. Pure function: no Angular, no DOM.
 * The same function runs for forms, grid cells and AI writes.
 *
 * Order: required → built-in rules for the storage → named validators.
 * Deliberate choice: user input is NEVER silently rounded. Typing 10.12345 into a
 * 3-decimal field is an error the user must fix. Only calculated values are rounded.
 *
 * Unknown validator names are skipped here; the engines report them as config warnings.
 */
export function validateValue(
  def: FieldDef,
  value: unknown,
  required: boolean,
  validators: ValidatorMap = {},
): ValidationError | null {
  const storage = storageOf(def);
  if (isEmptyValue(value) || (storage === 'boolean' && required && value === false)) {
    return required ? { code: ValidationCodes.required } : null;
  }
  const builtIn = validateBuiltIn(def, value);
  if (builtIn) return builtIn;

  for (const name of def.validators ?? []) {
    const error = validators[name]?.(value, def);
    if (error) return error;
  }
  return null;
}

function validateBuiltIn(def: FieldDef, value: unknown): ValidationError | null {
  const storage = storageOf(def);
  if (isOptionField(def)) {
    const values = storage === 'array' && Array.isArray(value) ? value : [value];
    return values.every((v) => isKnownOption(def, v)) ? null : { code: ValidationCodes.invalidOption };
  }

  switch (storage) {
    case 'text':
      if (def.maxLength && String(value).length > def.maxLength) {
        return { code: ValidationCodes.maxLength, params: { max: def.maxLength } };
      }
      return null;
    case 'number':
      return validateNumber(def, value);
    case 'date':
      return isValidDateOnly(value) ? null : { code: ValidationCodes.invalidDate };
    case 'datetime':
      return isValidDateTimeOffset(value) ? null : { code: ValidationCodes.invalidDateTime };
    case 'time':
      return typeof value === 'string' && TIME.test(value) ? null : { code: ValidationCodes.invalidTime };
    case 'boolean':
    case 'array':
      return null;
  }
}

function validateNumber(def: FieldDef, value: unknown): ValidationError | null {
  const decimal = typeof value === 'number' || typeof value === 'string' ? Decimal.from(value) : null;
  if (!decimal) return { code: ValidationCodes.invalidNumber };

  if (def.scale !== undefined && decimal.fractionDigits() > def.scale) {
    return { code: ValidationCodes.scaleExceeded, params: { scale: def.scale } };
  }
  if (def.precision !== undefined) {
    const maxIntegerDigits = def.precision - (def.scale ?? 0);
    if (decimal.integerDigits() > maxIntegerDigits) {
      return { code: ValidationCodes.precisionExceeded, params: { digits: maxIntegerDigits } };
    }
  }
  if (def.min !== undefined && decimal.compare(Decimal.from(def.min)!) < 0) {
    return { code: ValidationCodes.minValue, params: { min: def.min } };
  }
  if (def.max !== undefined && decimal.compare(Decimal.from(def.max)!) > 0) {
    return { code: ValidationCodes.maxValue, params: { max: def.max } };
  }
  return null;
}

function isKnownOption(def: FieldDef, value: unknown): boolean {
  // No static list = options come from an async source; the server re-checks. Don't block.
  const options = staticOptions(def);
  if (!options?.length) return true;
  return options.some((o) => String(o.code) === String(value));
}

/** Validator names used by `fields` that the registry doesn't know. For config warnings. */
export function unknownValidators(fields: readonly FieldDef[], validators: ValidatorMap): string[] {
  const missing = new Set<string>();
  for (const f of fields) for (const name of f.validators ?? []) if (!validators[name]) missing.add(`${f.name}: ${name}`);
  return [...missing];
}
