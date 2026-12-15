import { computed, signal } from '@angular/core';
import { FieldDef, FieldState, InputSource, Mode } from '../models/field';
import { GridDef } from '../models/grid';
import { SaveObj } from '../models/save-obj.model';
import {
  applyCalculations,
  buildCalculationGraph,
  CalculationGraph,
  contextValues,
  EMPTY_CALCULATION_GRAPH,
} from './calculation-graph';
import { resolveGridCellState } from './field-state';
import { validateValue, ValidationError, ValidatorMap } from './field-validation';
import { cloneDefault, normalizeInput, RejectedWrite, TRUSTED_SOURCES, WriteResult } from './normalize';
import { valuesEqual } from './values';

export type RowKey = string | number;

/** Canonical key for per-cell state. Use it for cellErrors, dirty cells and AI sources alike. */
export function cellKey(rowKey: RowKey, field: string): string {
  return `${rowKey}:${field}`;
}

const NEW_ROW_PREFIX = '_new_';

interface Entry<T> {
  readonly key: RowKey;
  readonly data: T;
  readonly isNew: boolean;
}

interface DeletedEntry<T> {
  readonly key: RowKey;
  readonly data: T; // ORIGINAL row, so its row version goes to the server
  readonly index: number;
}

export interface GridChangeTrackerOptions<T> {
  /**
   * The grid. `def().entity.rowKey` identifies rows, so they survive sort/filter/paging.
   * Entity fields drive calculations and validation; columns decide what is shown and editable.
   * Read reactively (pass a signal).
   */
  def: () => GridDef;
  /** Owned by the SCREEN (pass its mode signal). Detail makes every cell read-only. */
  mode: () => Mode;
  /** Extra defaults for new rows (applied after each field's `defaults.add`). */
  newRow?: () => Partial<T>;
  /** Named validators from the registry (`provideCfValidators`). */
  validators?: ValidatorMap;
  /** Where errors thrown by onChange handlers go. Default: console.error. */
  logError?: (error: unknown, context: string) => void;
  /**
   * Values from outside the rows that line formulas need, read with a `ctx_` prefix:
   * `{ rate: 6500 }` + formula `netWt * ctx_rate`. Typically header fields of the same document.
   * Change it later with setContext(), which recomputes every row.
   */
  context?: Readonly<Record<string, unknown>>;
}

export interface GridCellChange<T> {
  key: RowKey;
  field: string;
  value: unknown;
  /** The whole row after the write (calculations included). */
  row: T;
  /** Who wrote it. Calculated targets report 'system'. */
  source: InputSource;
}
export type GridCellChangeHandler<T> = (change: GridCellChange<T>) => void;

/**
 * Owns an editable grid's rows and turns edits into SaveObj<T> for the server's batch save.
 *
 * The parent screen creates it, loads server rows, and passes `tracker.rows()` to cf-grid.
 * cf-grid calls updateCell/addRow/deleteRows. On save the screen sends `tracker.saveObj()`
 * and, after success, reloads and calls `load(freshRows)` so new row versions arrive.
 *
 * Row status is DERIVED by diffing against the originals, not kept as flags.
 * Edit 10 → 12 → 10 and the row is clean again, so no pointless UPDATE is sent.
 */
export class GridChangeTracker<T extends Record<string, unknown>> {
  private seq = 0;
  private readonly entries = signal<readonly Entry<T>[]>([]);
  private readonly originals = signal<ReadonlyMap<RowKey, T>>(new Map());
  private readonly deleted = signal<readonly DeletedEntry<T>[]>([]);
  private readonly cellSources = signal<ReadonlyMap<string, InputSource>>(new Map());
  private readonly handlers = new Map<string, Set<GridCellChangeHandler<T>>>();

  /** ctx_-prefixed context values, as formulas see them. */
  private readonly context = signal<Readonly<Record<string, unknown>> | null>(null);

  constructor(private readonly options: GridChangeTrackerOptions<T>) {
    this.context.set(contextValues(options.context));
  }

  private readonly fields = computed(() => this.options.def().entity.fields);
  private readonly fieldMap = computed(() => new Map(this.fields().map((f) => [f.name, f] as const)));
  private readonly columnMap = computed(() => new Map(this.options.def().columns.map((c) => [c.field, c] as const)));

  /** Current rows in insertion order. Sorting/filtering is a view concern of cf-grid. */
  readonly rows = computed(() => this.entries().map((e) => e.data));

  private readonly keyByRow = computed(() => new Map(this.entries().map((e) => [e.data, e.key] as const)));
  private readonly entryByKey = computed(() => new Map(this.entries().map((e) => [e.key, e] as const)));

  private readonly calculation = computed<{ graph: CalculationGraph; error: Error | null }>(() => {
    try {
      return { graph: buildCalculationGraph(this.fields(), { allowContext: true }), error: null };
    } catch (e) {
      return { graph: EMPTY_CALCULATION_GRAPH, error: e as Error };
    }
  });
  readonly configError = computed(() => this.calculation().error);

  /** `${rowKey}:${field}` of every cell that differs from the loaded value (existing rows only). */
  readonly dirtyCells = computed<ReadonlySet<string>>(() => {
    const dirty = new Set<string>();
    const originals = this.originals();
    for (const entry of this.entries()) {
      if (entry.isNew) continue;
      const original = originals.get(entry.key)!;
      if (original === entry.data) continue; // untouched row: same reference, skip the diff
      for (const field of new Set([...Object.keys(original), ...Object.keys(entry.data)])) {
        if (!valuesEqual(original[field], entry.data[field])) dirty.add(cellKey(entry.key, field));
      }
    }
    return dirty;
  });

  private readonly modifiedKeys = computed<ReadonlySet<RowKey>>(() => {
    const keys = new Set<RowKey>();
    const byCell = this.dirtyCells();
    for (const entry of this.entries()) {
      if (entry.isNew) continue;
      const prefix = `${entry.key}:`;
      for (const c of byCell) if (c.startsWith(prefix)) { keys.add(entry.key); break; }
    }
    return keys;
  });

  readonly hasChanges = computed(
    () => this.deleted().length > 0 || this.modifiedKeys().size > 0 || this.entries().some((e) => e.isNew),
  );

  /** Ready-to-send payload for the server's batch save (executed server-side as Delete → Update → Add). */
  readonly saveObj = computed<SaveObj<T>>(() => {
    const modified = this.modifiedKeys();
    return {
      add: this.entries().filter((e) => e.isNew).map((e) => e.data),
      update: this.entries().filter((e) => modified.has(e.key)).map((e) => e.data),
      delete: this.deleted().map((d) => d.data),
    };
  });

  /**
   * Client validation for NEW and MODIFIED rows only (untouched server rows are trusted).
   * Keys are cellKey(rowKey, field), the same keys cf-grid uses for server cell errors.
   * Fields without a grid column are hidden, so they are not validated here (the server still checks).
   */
  readonly cellErrors = computed<ReadonlyMap<string, ValidationError>>(() => {
    const errors = new Map<string, ValidationError>();
    if (this.options.mode() === 'Detail') return errors;
    const modified = this.modifiedKeys();
    const validators = this.options.validators ?? {};

    for (const entry of this.entries()) {
      if (!entry.isNew && !modified.has(entry.key)) continue;
      for (const def of this.fields()) {
        const state = this.cellState(def, entry);
        if (!state.visible) continue;
        const error = validateValue(def, entry.data[def.name], state.required, validators);
        if (error) errors.set(cellKey(entry.key, def.name), error);
      }
    }
    return errors;
  });

  readonly isValid = computed(() => this.cellErrors().size === 0);

  // ---------------------------------------------------------------- queries

  /** Key of a row object from rows() or saveObj() (deleted rows included). New rows have a temporary key. */
  keyOf(row: T): RowKey | undefined {
    return this.keyByRow().get(row) ?? this.deleted().find((d) => d.data === row)?.key;
  }

  isNew(key: RowKey): boolean {
    return this.entryByKey().get(key)?.isNew ?? false;
  }

  isCellDirty(key: RowKey, field: string): boolean {
    return this.dirtyCells().has(cellKey(key, field));
  }

  sourceOf(key: RowKey, field: string): InputSource | undefined {
    return this.cellSources().get(cellKey(key, field));
  }

  /** Visibility/editability of one cell. cf-grid must use this, never the raw flags. */
  stateOf(key: RowKey, field: string): FieldState | undefined {
    const entry = this.entryByKey().get(key);
    const def = this.fieldMap().get(field);
    return entry && def ? this.cellState(def, entry) : undefined;
  }

  // ---------------------------------------------------------------- commands

  /** Replaces everything with fresh server rows (initial load, or right after a successful save). */
  load(rows: readonly T[]): void {
    const keyField = this.options.def().entity.rowKey;
    const entries = rows.map((data) => {
      const key = data[keyField] as RowKey | null | undefined;
      if (key === null || key === undefined) {
        throw new Error(`GridChangeTracker.load: row without '${keyField}'. Loaded rows must have keys.`);
      }
      return { key, data, isNew: false };
    });
    this.entries.set(entries);
    this.originals.set(new Map(entries.map((e) => [e.key, e.data])));
    this.deleted.set([]);
    this.cellSources.set(new Map());
  }

  /** Adds a row with defaults and runs calculations. Returns its temporary key ('_new_1', ...). */
  addRow(initial: Partial<T> = {}, index?: number): RowKey {
    const key = `${NEW_ROW_PREFIX}${++this.seq}`;
    const defaults: Record<string, unknown> = {};
    for (const def of this.fields()) {
      defaults[def.name] = cloneDefault(def.defaults?.add ?? null);
    }
    const merged = { ...defaults, ...this.options.newRow?.(), ...initial } as T;
    const data = applyCalculations(this.calculation().graph, merged, undefined, this.context()).values;

    this.entries.update((list) => {
      const next = [...list];
      next.splice(index ?? next.length, 0, { key, data, isNew: true });
      return next;
    });
    return key;
  }

  updateCell(key: RowKey, field: string, value: unknown, source: InputSource = 'user'): WriteResult {
    return this.updateRow(key, { [field]: value } as Partial<T>, source);
  }

  /** Same single-write-path contract as FormEngine.setFields, scoped to one row. */
  updateRow(key: RowKey, patch: Partial<T>, source: InputSource = 'user'): WriteResult {
    const entry = this.entryByKey().get(key);
    if (!entry) {
      return { ok: false, changed: [], rejected: Object.keys(patch).map((field) => ({ field, reason: 'unknownRow' as const })) };
    }

    const defs = this.fieldMap();
    const trusted = TRUSTED_SOURCES.has(source);
    const accepted: Record<string, unknown> = {};
    const rejected: RejectedWrite[] = [];

    for (const [field, raw] of Object.entries(patch)) {
      const def = defs.get(field);
      if (!def) {
        if (trusted) accepted[field] = raw;
        else rejected.push({ field, reason: 'unknownField' });
        continue;
      }
      const state = this.cellState(def, entry);
      if (!trusted && !state.editable) {
        rejected.push({ field, reason: state.reason ?? 'access' });
        continue;
      }
      accepted[field] = normalizeInput(def, raw);
    }

    const fields = Object.keys(accepted);
    if (!fields.length) return { ok: rejected.length === 0, changed: [], rejected };

    const merged = { ...entry.data, ...accepted } as T;
    const { values, changedTargets } = applyCalculations(this.calculation().graph, merged, fields, this.context());
    this.entries.update((list) => list.map((e) => (e.key === key ? { ...e, data: values } : e)));
    this.cellSources.update((map) => {
      const next = new Map(map);
      for (const f of fields) next.set(cellKey(key, f), source);
      for (const t of changedTargets) next.set(cellKey(key, t), 'system');
      return next;
    });

    for (const f of fields) this.emit({ key, field: f, value: values[f], row: values, source });
    for (const t of changedTargets) this.emit({ key, field: t, value: values[t], row: values, source: 'system' });
    return { ok: rejected.length === 0, changed: [...fields, ...changedTargets], rejected };
  }

  /**
   * Subscribe to changes of one field in ANY row, from every source. Returns the unsubscribe function.
   * Behaviour lives in the screen, so definitions stay plain JSON.
   */
  onChange(field: string, handler: GridCellChangeHandler<T>): () => void {
    let set = this.handlers.get(field);
    if (!set) this.handlers.set(field, (set = new Set()));
    set.add(handler);
    return () => set.delete(handler);
  }

  /** A human accepts a cell's value: its source becomes 'user' (clears the AI/scale marker). */
  confirm(key: RowKey, field: string): void {
    const k = cellKey(key, field);
    const current = this.cellSources().get(k);
    if (current === undefined || current === 'user') return;
    this.cellSources.update((map) => new Map(map).set(k, 'user'));
  }

  /**
   * New context values (e.g. the header's rate changed): recomputes every row whose formulas read a
   * changed ctx_ value. Recomputed cells are tagged 'system'; saved rows that change become updates.
   */
  setContext(context: Readonly<Record<string, unknown>>): void {
    const next = contextValues(context)!;
    const previous = this.context() ?? {};
    const changedNames = [...new Set([...Object.keys(next), ...Object.keys(previous)])].filter(
      (name) => !valuesEqual(next[name] ?? null, previous[name] ?? null),
    );
    this.context.set(next);
    if (!changedNames.length) return;

    const graph = this.calculation().graph;
    const changes: GridCellChange<T>[] = [];
    const sources = new Map(this.cellSources());
    this.entries.update((list) =>
      list.map((entry) => {
        const { values, changedTargets } = applyCalculations(graph, entry.data, changedNames, next);
        if (!changedTargets.length) return entry;
        for (const t of changedTargets) {
          sources.set(cellKey(entry.key, t), 'system');
          changes.push({ key: entry.key, field: t, value: values[t], row: values, source: 'system' });
        }
        return { ...entry, data: values };
      }),
    );
    this.cellSources.set(sources);
    for (const change of changes) this.emit(change);
  }

  /** New rows vanish; existing rows go to the delete list with their ORIGINAL data (original row version). */
  deleteRows(keys: Iterable<RowKey>): void {
    const toDelete = new Set(keys);
    if (!toDelete.size) return;
    const originals = this.originals();
    const removed: DeletedEntry<T>[] = [];

    this.entries().forEach((e, index) => {
      if (toDelete.has(e.key) && !e.isNew) removed.push({ key: e.key, data: originals.get(e.key)!, index });
    });
    this.entries.update((list) => list.filter((e) => !toDelete.has(e.key)));
    if (removed.length) this.deleted.update((list) => [...list, ...removed]);
  }

  /** Undo a delete (Ctrl+Z). The row returns in its original state and position. */
  restoreDeleted(key: RowKey): boolean {
    const item = this.deleted().find((d) => d.key === key);
    if (!item) return false;
    this.deleted.update((list) => list.filter((d) => d.key !== key));
    this.entries.update((list) => {
      const next = [...list];
      next.splice(Math.min(item.index, next.length), 0, { key, data: item.data, isNew: false });
      return next;
    });
    return true;
  }

  /** Discards edits on one existing row. */
  revertRow(key: RowKey): void {
    const original = this.originals().get(key);
    if (!original) return;
    this.entries.update((list) => list.map((e) => (e.key === key ? { ...e, data: original } : e)));
  }

  /** Discards everything: edits, new rows and deletes. */
  revertAll(): void {
    const originals = this.originals();
    const deleted = new Set(this.deleted().map((d) => d.key));
    const surviving = this.entries().filter((e) => !e.isNew).map((e) => e.key);
    const ordered = [...originals.keys()].filter((k) => deleted.has(k) || surviving.includes(k));
    this.entries.set(ordered.map((key) => ({ key, data: originals.get(key)!, isNew: false })));
    this.deleted.set([]);
    this.cellSources.set(new Map());
  }

  private cellState(def: FieldDef, entry: Entry<T>): FieldState {
    return resolveGridCellState(def, this.columnMap().get(def.name), this.options.def(), this.options.mode(), entry.isNew, entry.data);
  }

  private emit(change: GridCellChange<T>): void {
    for (const handler of this.handlers.get(change.field) ?? []) {
      // One failing handler must not stop the others or undo a write that already happened.
      try {
        handler(change);
      } catch (e) {
        (this.options.logError ?? ((err, ctx) => console.error(ctx, err)))(e, `GridChangeTracker.onChange(${change.field})`);
      }
    }
  }
}
