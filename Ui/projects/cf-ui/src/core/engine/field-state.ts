import { Access, Condition, FieldDef, FieldState, LockReason, Mode } from '../models/field';
import { GridColumnDef, GridDef } from '../models/grid';
import { isEmptyValue, matchesCompareValue } from './values';

type Values = Readonly<Record<string, unknown>>;

const RANK: Readonly<Record<Access, number>> = { hidden: 0, read: 1, edit: 2 };

/** The more restrictive of two access levels (hidden < read < edit). */
export function minAccess(a: Access, b: Access): Access {
  return RANK[a] <= RANK[b] ? a : b;
}

export function evaluateCondition(condition: Condition, values: Values): boolean {
  if ('all' in condition) return condition.all.every((c) => evaluateCondition(c, values));
  if ('any' in condition) return condition.any.some((c) => evaluateCondition(c, values));

  const value = values[condition.field];
  const hasPredicate = condition.in !== undefined || condition.notIn !== undefined || condition.empty !== undefined;
  if (!hasPredicate) return !isEmptyValue(value);
  if (condition.in !== undefined && !matchesCompareValue(value, condition.in)) return false;
  if (condition.notIn !== undefined && matchesCompareValue(value, condition.notIn)) return false;
  if (condition.empty !== undefined && isEmptyValue(value) !== condition.empty) return false;
  return true;
}

/** What the field's fired rules say. `access` undefined = no fired rule speaks about access. */
function evaluateRules(def: FieldDef, values: Values): { access?: Access; required: boolean } {
  let access: Access | undefined;
  let required = false;
  for (const rule of def.rules ?? []) {
    if (!evaluateCondition(rule.when, values)) continue;
    if (rule.then.access) access = access ? minAccess(access, rule.then.access) : rule.then.access;
    if (rule.then.required) required = true;
  }
  return { access, required };
}

/**
 * THE single source of truth for a field's state (docs/cf-ui-design.md §2):
 *
 *   access = min(ruleAccess ?? def.access ?? 'edit', def.modes[mode] ?? 'edit', structuralCap)
 *
 * - Rules DECIDE: when rules fire, the most restrictive fired access replaces def.access, so
 *   `access: 'hidden'` + a rule `then: { access: 'edit' }` reveals a field conditionally.
 * - Modes and structure CAP: nothing can exceed them.
 *     Detail → read · auto key in Add/Copy → read · any key in Edit → read
 * - required = visible AND mode ≠ Detail AND not auto-key-in-Add/Copy AND (def.required OR a fired rule says so).
 *   Required applies to read-only fields too, so a lookup-filled name is still enforced.
 */
export function resolveFieldState(def: FieldDef, mode: Mode, values: Values): FieldState {
  const rules = evaluateRules(def, values);
  const isNewRecord = mode === 'Add' || mode === 'Copy';
  const autoKeyOnNew = def.key === 'auto' && isNewRecord;

  // Every cap with the reason it gives, in documented order.
  const caps: [Access, LockReason][] = [
    [mode === 'Detail' ? 'read' : 'edit', 'detailMode'],
    [autoKeyOnNew ? 'read' : 'edit', 'autoKey'],
    [def.key && mode === 'Edit' ? 'read' : 'edit', def.key === 'auto' ? 'autoKey' : 'primaryKey'],
    [def.modes?.[mode] ?? 'edit', 'modeCap'],
    rules.access !== undefined ? [rules.access, 'rule'] : [def.access ?? 'edit', 'access'],
  ];
  const access = caps.reduce<Access>((acc, [cap]) => minAccess(acc, cap), 'edit');
  // The lock is named by the first cap that is as strict as the result
  // (hidden by a rule says 'rule', even in Detail mode).
  const reason = access === 'edit' ? null : caps.find(([cap]) => cap === access)![1];

  const visible = access !== 'hidden';
  const required = visible && mode !== 'Detail' && !autoKeyOnNew && (!!def.required || rules.required);
  return { access, visible, editable: access === 'edit', required, reason };
}

/**
 * Cell state in a grid: the field state for the ROW, then the grid's own caps.
 *
 * - The row is judged as a record of its own: a new row is 'Add', an existing row is 'Edit'
 *   (Detail stays Detail). So a primary key is editable only on new rows, and `modes: { Edit: 'read' }`
 *   means "can't change after the row was saved", exactly as in a form.
 * - A field the grid has no column for is hidden.
 * - A cell is editable only if the column opts in (`editable: true`) AND the grid is editable.
 *   Otherwise it is read with reason 'access'.
 */
export function resolveGridCellState(
  def: FieldDef,
  column: GridColumnDef | undefined,
  grid: Pick<GridDef, 'editable'>,
  mode: Mode,
  isNewRow: boolean,
  values: Values,
): FieldState {
  const rowMode: Mode = mode === 'Detail' ? 'Detail' : isNewRow ? 'Add' : 'Edit';
  const state = resolveFieldState(def, rowMode, values);
  if (!column) return { ...state, access: 'hidden', visible: false, editable: false, required: false, reason: state.reason ?? 'access' };
  if (state.editable && !(grid.editable && column.editable)) {
    return { ...state, access: 'read', editable: false, reason: 'access' };
  }
  return state;
}
