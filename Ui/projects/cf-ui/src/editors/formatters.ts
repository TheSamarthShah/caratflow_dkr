import { inject } from '@angular/core';
import { CF_TEXT_RESOLVER, CfFormatter, FieldDef, isValidDateOnly, isValidDateTimeOffset, staticOptions } from '@cf/ui/core';
import { lookupDisplayField } from './lookup/lookup-fields';
import { formatNumberValue } from './number-editor/number-format';

const pad = (n: number) => String(n).padStart(2, '0');

/** 'YYYY-MM-DD' → 'dd/MM/yyyy' by string slicing: no Date, so no time zone can shift the day. */
export function formatDateOnly(value: unknown): string {
  if (!isValidDateOnly(value)) return value === null || value === undefined ? '' : String(value);
  return `${value.slice(8, 10)}/${value.slice(5, 7)}/${value.slice(0, 4)}`;
}

/** ISO instant → 'dd/MM/yyyy HH:mm' in the browser's time zone. */
export function formatDateTime(value: unknown): string {
  if (!isValidDateTimeOffset(value)) return value === null || value === undefined ? '' : String(value);
  const d = new Date(value as string);
  return `${pad(d.getDate())}/${pad(d.getMonth() + 1)}/${d.getFullYear()} ${pad(d.getHours())}:${pad(d.getMinutes())}`;
}

/**
 * Built-in formatters (Detail mode, read-only cells). A factory, because option labels and
 * Yes/No go through CF_TEXT_RESOLVER. Options from an async source show their code.
 */
export function builtInFormatters(): Record<string, CfFormatter> {
  const t = inject(CF_TEXT_RESOLVER);
  const label = (def: FieldDef, code: unknown) => {
    const option = staticOptions(def)?.find((o) => String(o.code) === String(code));
    return option ? t(option.label) : code === null || code === undefined ? '' : String(code);
  };
  const text: CfFormatter = (v) => (v === null || v === undefined ? '' : String(v));
  // A lookup stores an id; show the display text the same pick wrote into the row (see lookupDisplayField).
  const lookup: CfFormatter = (v, def, row) => {
    const target = lookupDisplayField(def);
    const shown = target ? row?.[target] : undefined;
    return shown !== null && shown !== undefined && shown !== '' ? String(shown) : text(v, def);
  };

  return {
    text,
    textarea: text,
    lookup,
    time: text,
    number: (v, def) => formatNumberValue(v, def.scale),
    date: formatDateOnly,
    datetime: formatDateTime,
    select: (v, def) => label(def, v),
    radio: (v, def) => label(def, v),
    multiselect: (v, def) => (Array.isArray(v) ? v.map((code) => label(def, code)).join(', ') : label(def, v)),
    checkbox: (v) => t(v === true ? 'CF_YES' : 'CF_NO'),
    // Storage fallbacks for custom types without their own formatter.
    boolean: (v) => t(v === true ? 'CF_YES' : 'CF_NO'),
    array: (v) => (Array.isArray(v) ? v.join(', ') : v === null || v === undefined ? '' : String(v)),
  };
}
