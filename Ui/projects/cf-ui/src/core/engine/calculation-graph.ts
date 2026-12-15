import { FieldDef } from '../models/field';
import { CompiledFormula, compileFormula, evaluateFormula, FormulaError } from './formula';

/** Default scale for a calculated field that forgot `scale` (a build warning is emitted). */
const FALLBACK_SCALE = 4;

/**
 * Formula refs with this prefix read a CONTEXT value instead of a field: `netWt * ctx_rate` reads
 * `context.rate`. Grids use it for header values a line formula needs (docs §6a).
 */
export const CONTEXT_PREFIX = 'ctx_';

export interface CalculatedField {
  readonly target: string;
  readonly formula: CompiledFormula;
  readonly scale: number;
  /** The formula reads at least one ctx_ value. */
  readonly usesContext: boolean;
}

export interface CalculationGraphOptions {
  /** Allow `ctx_*` refs (GridChangeTracker with a `context`). Off by default: a typo stays an error. */
  allowContext?: boolean;
}

/**
 * Dependency graph of all fields with a `formula`, built once per field set.
 *
 * - `order` is a topological order: every target appears after the targets it depends on,
 *   so one pass computes chains like grossWt → netWt → fineWt → metalValue correctly.
 * - `dependents` lets a single field change recompute only what is downstream of it.
 */
export interface CalculationGraph {
  readonly fields: ReadonlyMap<string, CalculatedField>;
  readonly order: readonly string[];
  readonly dependents: ReadonlyMap<string, ReadonlySet<string>>;
  readonly warnings: readonly string[];
}

export class CalculationGraphError extends Error {
  constructor(message: string, readonly fields: readonly string[] = []) {
    super(message);
    this.name = 'CalculationGraphError';
  }
}

export const EMPTY_CALCULATION_GRAPH: CalculationGraph = {
  fields: new Map(),
  order: [],
  dependents: new Map(),
  warnings: [],
};

/**
 * Throws CalculationGraphError for a bad formula, an unknown field reference, or a cycle.
 * These are configuration bugs, so failing loudly at build time beats wrong numbers on a bill.
 */
export function buildCalculationGraph(fieldDefs: readonly FieldDef[], options: CalculationGraphOptions = {}): CalculationGraph {
  const known = new Set(fieldDefs.map((f) => f.name));
  const fields = new Map<string, CalculatedField>();
  const warnings: string[] = [];

  for (const def of fieldDefs) {
    if (!def.formula?.trim()) continue;

    let formula: CompiledFormula;
    try {
      formula = compileFormula(def.formula);
    } catch (e) {
      const msg = e instanceof FormulaError ? e.message : String(e);
      throw new CalculationGraphError(`Field '${def.name}': ${msg}`, [def.name]);
    }

    const isContextRef = (r: string) => !!options.allowContext && r.startsWith(CONTEXT_PREFIX) && !known.has(r);
    const unknown = formula.refs.filter((r) => !known.has(r) && !isContextRef(r));
    if (unknown.length) {
      throw new CalculationGraphError(
        `Field '${def.name}' references unknown field(s): ${unknown.join(', ')}`,
        [def.name, ...unknown],
      );
    }

    if (def.scale === undefined) {
      warnings.push(`Calculated field '${def.name}' has no scale; rounding to ${FALLBACK_SCALE}.`);
    }
    fields.set(def.name, {
      target: def.name,
      formula,
      scale: def.scale ?? FALLBACK_SCALE,
      usesContext: formula.refs.some(isContextRef),
    });
  }

  // dependents: source field → targets that read it directly
  const dependents = new Map<string, Set<string>>();
  for (const { target, formula } of fields.values()) {
    for (const ref of formula.refs) {
      if (!dependents.has(ref)) dependents.set(ref, new Set());
      dependents.get(ref)!.add(target);
    }
  }

  // Kahn's algorithm: repeatedly take targets whose calculated inputs are all already ordered.
  // Anything left over is part of a cycle (a → b → a, or a self-reference).
  const inDegree = new Map<string, number>();
  for (const { target, formula } of fields.values()) {
    inDegree.set(target, formula.refs.filter((r) => fields.has(r)).length);
  }
  const queue = [...inDegree].filter(([, d]) => d === 0).map(([t]) => t);
  const order: string[] = [];
  while (queue.length) {
    const target = queue.shift()!;
    order.push(target);
    for (const next of dependents.get(target) ?? []) {
      const d = inDegree.get(next)! - 1;
      inDegree.set(next, d);
      if (d === 0) queue.push(next);
    }
  }
  if (order.length !== fields.size) {
    const cyclic = [...inDegree].filter(([, d]) => d > 0).map(([t]) => t);
    throw new CalculationGraphError(`Circular formula between: ${cyclic.join(', ')}`, cyclic);
  }

  return { fields, order, dependents, warnings };
}

export interface CalculationResult<T extends Record<string, unknown>> {
  /** Same object reference when nothing changed (cheap signal equality). */
  readonly values: T;
  readonly changedTargets: readonly string[];
}

/** `{ rate: 6500 }` → `{ ctx_rate: 6500 }`: the names formulas use. */
export function contextValues(context: Readonly<Record<string, unknown>> | null | undefined): Record<string, unknown> | null {
  if (!context) return null;
  return Object.fromEntries(Object.entries(context).map(([k, v]) => [CONTEXT_PREFIX + k, v]));
}

/**
 * Recomputes calculated fields.
 * @param changed fields that just changed (ctx_ names for context changes); omit to recompute everything.
 * @param context ctx_-prefixed values (see contextValues); never copied into the row.
 */
export function applyCalculations<T extends Record<string, unknown>>(
  graph: CalculationGraph,
  values: T,
  changed?: Iterable<string>,
  context?: Readonly<Record<string, unknown>> | null,
): CalculationResult<T> {
  if (graph.order.length === 0) return { values, changedTargets: [] };

  const dirty = changed ? new Set(changed) : null;
  let next: Record<string, unknown> = values;
  const changedTargets: string[] = [];

  for (const target of graph.order) {
    const calc = graph.fields.get(target)!;
    if (dirty && !calc.formula.refs.some((r) => dirty.has(r))) continue;

    // Context values sit UNDER the row (a real field named ctx_x would win), and never land in it.
    const result = evaluateFormula(calc.formula, calc.usesContext && context ? { ...context, ...next } : next);
    const rounded = result ? result.round(calc.scale).toNumber() : null;
    if (!Object.is(rounded, next[target] ?? null)) {
      if (next === values) next = { ...values }; // copy on first write: callers get immutability for free
      next[target] = rounded;
      changedTargets.push(target);
      dirty?.add(target); // downstream targets must see the new value
    }
  }
  return { values: next as T, changedTargets };
}
