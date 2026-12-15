import { FieldDef, LookupDef } from '@cf/ui/core';

/**
 * Pure helpers for a lookup field's metadata (docs/cf-ui-design.md §6b). No DOM, no Angular.
 */

/** The row field that holds a lookup's display text: the `map` target fed from `displayField`, if any. */
export function lookupDisplayField(def: FieldDef): string | null {
  const lookup = def.lookup;
  if (!lookup) return null;
  if (lookup.textField) return lookup.textField;
  return Object.entries(lookup.map ?? {}).find(([, from]) => from === lookup.displayField)?.[0] ?? null;
}

/** ONE patch for a pick: the field gets `valueField`, every `map` target gets its row field. */
export function lookupPatch(field: string, lookup: LookupDef, row: Readonly<Record<string, unknown>>): Record<string, unknown> {
  const patch: Record<string, unknown> = { [field]: row[lookup.valueField] ?? null };
  if (lookup.textField) patch[lookup.textField] = row[lookup.displayField] ?? null;
  for (const [target, from] of Object.entries(lookup.map ?? {})) patch[target] = row[from] ?? null;
  return patch;
}

/** The patch that forgets a pick: the field and EVERY mapped field, so no stale party id stays behind. */
export function lookupClearPatch(field: string, lookup: LookupDef): Record<string, unknown> {
  const patch: Record<string, unknown> = { [field]: null };
  if (lookup.textField) patch[lookup.textField] = null;
  for (const target of Object.keys(lookup.map ?? {})) patch[target] = null;
  return patch;
}

/** Server params from the current row: `{ metalType: 'metal' }` → `{ metalType: row.metal }`. */
export function lookupParams(lookup: LookupDef, row: Readonly<Record<string, unknown>>): Record<string, unknown> {
  return Object.fromEntries(Object.entries(lookup.params ?? {}).map(([param, field]) => [param, row[field] ?? null]));
}

/** Fields named in `params` that are still empty. Every declared param is required (docs §6b). */
export function missingParamFields(lookup: LookupDef, row: Readonly<Record<string, unknown>>): string[] {
  return Object.values(lookup.params ?? {}).filter((field) => {
    const v = row[field];
    return v === null || v === undefined || v === '' || (Array.isArray(v) && v.length === 0);
  });
}

export function isEmptyValue(v: unknown): boolean {
  return v === null || v === undefined || v === '';
}
