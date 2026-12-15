import { FieldDef, InputSource, LockReason, Option, Storage } from '../models/field';
import { toDateOnly } from './date-only';
import { parseNumberInput } from './decimal';

/** Sources allowed to write read-only/hidden fields (lookup fill, server/system updates). */
export const TRUSTED_SOURCES: ReadonlySet<InputSource> = new Set<InputSource>(['lookup', 'system']);

export interface RejectedWrite {
  field: string;
  reason: LockReason | 'unknownField' | 'unknownRow';
}

/** Result of any write. An AI agent gets told exactly which fields were refused and why. */
export interface WriteResult {
  ok: boolean;
  /** Fields actually written, including calculated targets that changed as a consequence. */
  changed: readonly string[];
  rejected: readonly RejectedWrite[];
}

const BUILT_IN_STORAGE: Readonly<Record<string, Storage>> = {
  text: 'text',
  textarea: 'text',
  // 'lookup' is not listed: it stores the lookup's valueField (often a numeric id), so it uses the
  // field's declared `storage` like a custom type (e.g. storage: 'number' keeps id 7 as 7, not '7').
  number: 'number',
  date: 'date',
  datetime: 'datetime',
  time: 'time',
  checkbox: 'boolean',
  multiselect: 'array',
  // select / radio store whatever the option codes are; see isOptionField()
  select: 'text',
  radio: 'text',
};

/** Which built-in value rules apply. Built-in types decide themselves; a custom type declares `storage`
 *  (e.g. 'weight' → 'number'), defaulting to 'text'. */
export function storageOf(def: FieldDef): Storage {
  return BUILT_IN_STORAGE[def.type] ?? def.storage ?? 'text';
}

/** Static options, or null when there are none or they come from an async source. */
export function staticOptions(def: FieldDef): readonly Option[] | null {
  return Array.isArray(def.options) ? def.options : null;
}

/** Values are option codes: select / radio / multiselect, or any field with a static option list. */
export function isOptionField(def: FieldDef): boolean {
  return def.type === 'select' || def.type === 'radio' || def.type === 'multiselect' || staticOptions(def) !== null;
}

/**
 * Converts raw input from ANY source into the canonical stored shape for the field.
 * Keyboard, AI, scale and barcode all pass through here, so state never holds two shapes of the same value.
 *
 *  number    '1,23,456.780' → 123456.78 ; unparseable text is kept as-is so validation can flag it
 *  date      Date → 'YYYY-MM-DD' using LOCAL parts (no IST → UTC shift)
 *  datetime  Date → ISO UTC string. Correct here because a TIMESTAMPTZ is an instant, not a calendar day
 *  time      trimmed 'HH:mm[:ss]' string
 *  options   '1' → 1 when the option code is numeric (AI and DOM give strings)
 *  boolean   'true' / true → true
 *  array     one value → [value]; null → []
 */
export function normalizeInput(def: FieldDef, raw: unknown): unknown {
  const storage = storageOf(def);
  if (storage === 'array') {
    return Array.isArray(raw) ? raw.map((v) => matchOptionCode(def, v)) : raw == null ? [] : [matchOptionCode(def, raw)];
  }
  if (isOptionField(def)) return matchOptionCode(def, raw);

  switch (storage) {
    case 'number': {
      const parsed = parseNumberInput(raw);
      return parsed.ok ? parsed.value : raw;
    }
    case 'date':
      if (raw instanceof Date) return toDateOnly(raw);
      return trimmedOrNull(raw);
    case 'datetime':
      if (raw instanceof Date) return Number.isNaN(raw.getTime()) ? null : raw.toISOString();
      return trimmedOrNull(raw);
    case 'time':
      return trimmedOrNull(raw);
    case 'boolean':
      return raw === true || raw === 'true' || raw === 1 || raw === '1';
    case 'text':
      return raw === null || raw === undefined ? null : typeof raw === 'string' ? raw : String(raw);
  }
}

function trimmedOrNull(raw: unknown): unknown {
  return typeof raw === 'string' ? raw.trim() || null : (raw ?? null);
}

function matchOptionCode(def: FieldDef, raw: unknown): unknown {
  if (raw === null || raw === undefined || raw === '') return null;
  const option = staticOptions(def)?.find((o) => String(o.code) === String(raw));
  return option ? option.code : raw;
}

/** Deep-ish copy for default values so two new rows never share the same array/object. */
export function cloneDefault<T>(value: T): T {
  return value !== null && typeof value === 'object' ? structuredClone(value) : value;
}
