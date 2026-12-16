/**
 * Field definitions: what the data IS (docs/cf-ui-design.md §2).
 * Plain JSON on purpose: no functions, so definitions can come from TS today and from the DB or an AI tomorrow.
 * Forms, grids and filters only reference fields by `name`.
 */

export type Mode = 'Add' | 'Edit' | 'Copy' | 'Detail';
export type Access = 'edit' | 'read' | 'hidden'; // ordered: hidden < read < edit

/** Built-ins plus any type the app registers. `(string & {})` keeps autocomplete for the
 *  built-in names while still allowing custom strings such as 'weight' or 'gstin'. */
export type FieldType =
  | 'text' | 'textarea' | 'number' | 'date' | 'datetime' | 'time'
  | 'select' | 'multiselect' | 'radio' | 'checkbox' | 'lookup'
  | (string & {});

export type Storage = 'text' | 'number' | 'date' | 'datetime' | 'time' | 'boolean' | 'array';

export interface FieldDef {
  name: string;                  // property name in the data object
  label: string;                 // text key → CF_TEXT_RESOLVER
  type: FieldType;
  storage?: Storage;             // only for custom types: which built-in rules apply (e.g. weight → 'number')

  key?: 'primary' | 'auto';      // primary: user-entered, locked after create; auto: server-generated
  access?: Access;               // default 'edit'
  modes?: Partial<Record<Mode, Access>>;   // cap per mode, e.g. { Edit: 'read' } = "can't change after create"
  required?: boolean;
  rules?: Rule[];

  maxLength?: number;
  min?: number;
  max?: number;
  precision?: number;            // NUMERIC(p, s)
  scale?: number;
  validators?: string[];         // named validators from the registry, e.g. ['gstin']

  options?: Option[] | { source: string; params?: Record<string, string> };  // static, or a named async source
  formula?: string;              // e.g. 'round(netWt * touch / 100, 3)'
  lookup?: LookupDef;            // used when type === 'lookup' (docs §6b)

  defaults?: { add?: unknown; copy?: 'keep' | 'clear' | { value: unknown } };   // copy default: 'keep'
  secret?: boolean;              // password-style with reveal toggle
  align?: 'start' | 'center' | 'end';
  prefix?: string;               // text key shown before the value in a form, e.g. '₹' (never stored; grids put units in the header)
  suffix?: string;               // text key shown after the value in a form, e.g. 'g', '%' (never stored)
  placeholder?: string;
  hint?: string;
  serverName?: string;           // server field name, for mapping INLINE messages (e.g. 'gross_wt')
  props?: Record<string, unknown>;   // free settings for custom editors (scale port, barcode prefix…)
}

/**
 * Declarative only: says WHICH server-registered lookup to use, never what table/SQL to query.
 * The field itself stores `valueField` (e.g. the party id); `map` fills other fields from the same pick.
 */
export interface LookupDef {
  textField?: string;            // local field holding displayField for read-only views
  id: string;                        // server-registered lookup id, e.g. 'party.customer', 'item.tag'
  valueField: string;                // lookup row field stored in this field, e.g. 'id'
  displayField: string;              // lookup row field shown in the input, e.g. 'name'
  codeField?: string;                // exact-match fast path on Enter: code / phone / tag no / barcode
  map?: Record<string, string>;      // other target field ← lookup row field (e.g. { partyName: 'name' })
  params?: Record<string, string>;   // server param ← current value of a field (dependent lookups)
  minChars?: number;                 // type-ahead starts after this many characters (default 1)
}

export interface Option { code: string | number | boolean; label: string }

/** Rules live on the TARGET field: "gstin is required when partyType is B2B". */
export interface Rule {
  when: Condition;
  then: { access?: Access; required?: boolean };
}

/**
 * `{ field }` alone means "field has a value". With several of in / notIn / empty, all must hold.
 * Values compare loosely ('1' matches 1), because AI and the DOM hand over strings.
 */
export type Condition =
  | { field: string; in?: unknown[]; notIn?: unknown[]; empty?: boolean }
  | { all: Condition[] }
  | { any: Condition[] };

export interface EntityDef {
  name: string;                  // 'party', 'saleLine'
  fields: FieldDef[];
  rowKey: string;                // 'id'
  rowVersion?: string;           // name of the row-version field, e.g. 'rowVersion' (an integer the
                                 // server's audit trigger increments); sent back unchanged for concurrency
}

export interface FieldState {
  access: Access;
  visible: boolean;              // access !== 'hidden'
  editable: boolean;             // access === 'edit'
  required: boolean;
  reason: LockReason | null;     // why not editable: for tooltips and AI refusals
}
export type LockReason = 'detailMode' | 'autoKey' | 'primaryKey' | 'modeCap' | 'rule' | 'access';

/**
 * Who wrote a value. Every write (keyboard, AI, weighing scale, barcode gun, lookup)
 * goes through the same engine path and is tagged with its source, so the UI can
 * highlight AI-filled values for confirmation and the audit trail can record origin.
 *
 * - Untrusted sources ('user' | 'ai' | 'scale' | 'barcode') may only write EDITABLE fields.
 * - Trusted internal sources ('lookup' | 'system') may also fill read-only fields
 *   (e.g. a name filled from a lookup screen).
 */
export type InputSource = 'user' | 'ai' | 'scale' | 'barcode' | 'lookup' | 'system';
