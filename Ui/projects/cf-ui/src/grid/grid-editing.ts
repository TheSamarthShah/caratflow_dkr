import { computed, effect, inject, signal, Signal, Type, untracked } from '@angular/core';
import {
  cellKey, CF_ERROR_LOGGER, CF_TEXT_RESOLVER, CfFieldContext, CfPartError, CfRegistry,
  createEditorHooks, createEmptySaveObj, FieldDef, FieldMessage, GridChangeTracker, GridDef, InputSource, Mode,
  RowKey, ValidationError, valuesEqual, WriteResult,
} from '@cf/ui/core';
import { GridRow } from './grid-query';

export type ServerErrors = ReadonlyMap<string, string | FieldMessage | ValidationError>;

export interface EditSession {
  key: RowKey;
  field: string;
  order: RowKey[];
  inputs: { ctx: CfFieldContext };
  restore(): void;
  /** The key that opened the editor ('5', 'F2'), or null (Enter, double-click, Ctrl+Insert). */
  opener: string | null;
  /** Printable keys from the opener until the editor has focus: the editor starts with them (ctx.start). */
  typed: string;
  /** The editor has focus: from now on keys go to it directly. */
  ready: boolean;
  /** Enter arrived before the editor was ready (end of a scan burst): commit as soon as it is. */
  enter: boolean;
}

interface EditOptions<T extends GridRow> {
  def: Signal<GridDef>;
  mode: Signal<Mode>;
  inputRows: Signal<readonly T[]>;
  context: Signal<Readonly<GridRow>>;
  serverErrors: Signal<ServerErrors>;
  move(direction: 1 | -1): void;
  cancel(): void;
}

/** All state that belongs to an editable document. Coordinates use keys even during a sort. */
export class GridEditing<T extends GridRow> {
  readonly registry = inject(CfRegistry);
  readonly text = inject(CF_TEXT_RESOLVER);
  readonly log = inject(CF_ERROR_LOGGER);
  readonly tracker = signal<GridChangeTracker<T> | null>(null);
  readonly session = signal<EditSession | null>(null);
  readonly editor = signal<Type<unknown> | null>(null);
  readonly trailing = signal<RowKey | null>(null);
  readonly inserted = signal<{ key: RowKey; index: number } | null>(null);
  readonly enabled = computed(() => !!this.options.def().editable && this.options.mode() !== 'Detail');
  private readonly loaded = signal<readonly T[] | null>(null);
  private readonly editorErrors = signal(new Map<string, ValidationError>());
  private readonly undoStack: { key: RowKey; restore(): void }[] = [];
  readonly rows = computed(() => this.tracker()?.rows() ?? this.loaded() ?? this.options.inputRows());
  readonly saveObj = computed(() => this.tracker()?.saveObj() ?? createEmptySaveObj<T>());
  readonly dirty = computed(() => !!this.tracker()?.hasChanges());
  readonly valid = computed(() => !this.tracker()?.configError() && !this.cellErrors().size);
  private readonly errorRows = computed(() => {
    const rows = this.rows();
    if (!this.editorErrors().size) return rows;
    const drafts = [this.trailing(), this.inserted()?.key].flatMap(key => {
      const draft = key == null ? undefined : this.tracker()?.rowOf(key);
      return draft ? [draft] : [];
    });
    return [...rows, ...drafts];
  });
  /**
   * The value each server-rejected cell had when the errors arrived. A server error describes THAT value,
   * so it shows only while the cell still holds it: any edit clears it, and typing it back brings it back.
   * Recomputed only when the serverErrors input changes (the rows are read untracked).
   */
  private readonly rejectedValues = computed(() => {
    const errors = this.options.serverErrors();
    const values = new Map<string, unknown>();
    if (!errors.size) return values;
    untracked(() => {
      for (const row of this.errorRows()) {
        const key = this.keyOf(row);
        for (const { field } of this.options.def().columns) {
          const id = cellKey(key, field);
          if (errors.has(id)) values.set(id, row[field]);
        }
      }
    });
    return values;
  });
  readonly cellErrors = computed(() => {
    const result = new Map<string, string>();
    const tracker = this.tracker();
    const errors = new Map<string, string | ValidationError | FieldMessage>(tracker?.cellErrors());
    for (const [key, error] of this.editorErrors()) errors.set(key, error);
    const server = this.options.serverErrors();
    const rejected = this.rejectedValues();
    if (!errors.size && !server.size) return result;
    for (const row of this.errorRows()) {
      const key = this.keyOf(row);
      for (const { field } of this.options.def().columns) {
        const id = cellKey(key, field);
        const stale = rejected.has(id) && valuesEqual(rejected.get(id), row[field]) ? server.get(id) : undefined;
        const error = stale ?? errors.get(id);
        if (error) result.set(id, typeof error === 'string' ? error :
          'text' in error ? error.text : this.text(error.code, error.params));
      }
    }
    return result;
  });
  readonly errors = computed<readonly CfPartError[]>(() => {
    const errors = this.cellErrors();
    if (!errors.size) return [];
    const result: CfPartError[] = [];
    for (const row of this.errorRows()) {
      const rowKey = this.keyOf(row);
      for (const { field } of this.options.def().columns) {
        const text = errors.get(cellKey(rowKey, field));
        if (text) result.push({ rowKey, field, text, label: this.label(field) });
      }
    }
    return result;
  });

  /**
   * What forces a reload: new rows, a new mode, or a def whose STRUCTURE differs (row key, column names,
   * and the flags that decide whether a tracker / trailing row exists). A new def object with the same
   * structure must not drop unsaved edits: the tracker reads `def` live, so rule and formula changes still apply.
   * `computed(..., { equal })` only notifies dependents when `equal` says the value really changed.
   */
  private readonly reloadKey = computed(() => {
    const def = this.options.def();
    return {
      rows: this.options.inputRows(), mode: this.options.mode(), rowKey: def.entity.rowKey,
      columns: def.columns.map(c => c.field).join('\u0000'), enabled: this.enabled(), allowAdd: def.allowAdd !== false,
    };
  }, { equal: (a, b) => a.rows === b.rows && a.mode === b.mode && a.rowKey === b.rowKey &&
    a.columns === b.columns && a.enabled === b.enabled && a.allowAdd === b.allowAdd });

  constructor(private readonly options: EditOptions<T>) {
    // Reload only on an input change. Reading live tracker signals here would reset every keystroke.
    effect(() => {
      const { rows } = this.reloadKey();
      untracked(() => this.load(rows));
    });
    effect(() => {
      const context = options.context();
      const tracker = this.tracker();
      untracked(() => tracker?.setContext(context));
    });
    effect(() => {
      const error = this.tracker()?.configError();
      if (error) this.log(error, 'cf-grid config');
    });
  }

  load(rows: readonly T[]) {
    this.session.set(null);
    this.editor.set(null);
    this.editorErrors.set(new Map());
    this.inserted.set(null);
    this.trailing.set(null);
    this.undoStack.length = 0;
    this.loaded.set(rows);
    if (!this.enabled()) {
      this.tracker.set(null);
      return;
    }
    const tracker = new GridChangeTracker<T>({
      def: this.options.def, mode: this.options.mode, validators: this.registry.validators,
      logError: this.log, context: this.options.context(),
    });
    tracker.load(rows);
    this.tracker.set(tracker);
    if (this.options.def().allowAdd !== false) this.trailing.set(tracker.addRow({}, undefined, true));
  }

  keyOf(row: T) {
    return this.tracker()?.keyOf(row) ?? row[this.options.def().entity.rowKey] as RowKey;
  }

  private label(field: string) {
    const def = this.options.def().entity.fields.find(f => f.name === field);
    return this.text(def?.label ?? field);
  }

  project(rows: readonly T[]): readonly T[] {
    const tracker = this.tracker();
    if (!tracker) return rows;
    // Freeze the visible order while typing so a sort/filter cannot destroy the input mid-write.
    const session = this.session();
    if (session) return session.order.map(key => tracker.rowOf(key)!);
    const result = [...rows];
    const insert = this.inserted();
    if (insert) result.splice(insert.index, 0, tracker.rowOf(insert.key)!);
    const blank = this.trailing();
    if (blank !== null) result.push(tracker.rowOf(blank)!);
    return result;
  }

  insert(after: RowKey, index: number) {
    const tracker = this.tracker()!;
    if (after === this.trailing()) return after;
    const at = tracker.rows().findIndex(r => tracker.keyOf(r) === after);
    const key = tracker.addRow({}, at + 1, true);
    this.inserted.set({ key, index });
    return key;
  }

  remove(key: RowKey) {
    const restore = this.tracker()?.removeForUndo(key);
    if (!restore) return false;
    this.undoStack.push({ key, restore });
    return true;
  }

  undo() {
    const item = this.undoStack.pop();
    item?.restore();
    return item?.key;
  }

  private promote(key: RowKey) {
    const tracker = this.tracker()!;
    if (!tracker.commitDraft(key)) return false;
    if (key === this.trailing()) this.trailing.set(tracker.addRow({}, undefined, true));
    return true;
  }

  setCell(key: RowKey, field: string, value: unknown, source: InputSource): WriteResult {
    const tracker = this.tracker();
    if (!tracker) return { ok: false, changed: [], rejected: [{ field, reason: 'access' }] };
    const result = tracker.updateCell(key, field, value, source);
    if (result.ok && tracker.isDraft(key) && !this.session()) this.promote(key);
    return result;
  }

  begin(key: RowKey, def: FieldDef, order: RowKey[], opener: string | null, typed: string) {
    const tracker = this.tracker()!;
    const field = def.name;
    const id = cellKey(key, field);
    const checkpoint = tracker.checkpoint(key);
    const written = new Set<string>();
    const previousError = this.editorErrors().get(id);
    const row = computed(() => tracker.rowOf(key)!);
    const write = (patch: Readonly<GridRow>, source: InputSource = 'user'): WriteResult => {
      if (this.session() !== session) return { ok: false, changed: [], rejected: [] };
      const result = tracker.updateRow(key, patch as Partial<T>, source);
      for (const name of result.changed) if (Object.hasOwn(patch, name)) written.add(name);
      return result;
    };
    const setError = (error: ValidationError | null) => {
      if (this.session() !== session) return;
      const next = new Map(this.editorErrors());
      if (error) next.set(id, error);
      else next.delete(id);
      this.editorErrors.set(next);
    };
    const ctx: CfFieldContext = {
      def, row, variant: 'cell',
      value: computed(() => row()?.[field]),
      state: computed(() => tracker.stateOf(key, field)!),
      source: computed(() => tracker.sourceOf(key, field) ?? null),
      error: computed(() => this.cellErrors().get(id) ?? null),
      set: (value, source) => write({ [field]: value }, source),
      setMany: write, setError, labelOf: name => this.label(name),
      touch: () => undefined, // The grid already displays live validation on modified rows.
      next: (direction = 1) => { if (this.session() === session) this.options.move(direction); },
      cancel: () => { if (this.session() === session) this.options.cancel(); },
      // A getter: the editor reads it when it first renders, after a lazy chunk may have let more scan keys in.
      get start() { return session.opener === null ? undefined : { key: session.opener, text: session.typed }; },
      ...createEditorHooks(),
    };
    const session: EditSession = {
      key, field, order, inputs: { ctx }, opener, typed, ready: false, enter: false,
      restore: () => { checkpoint(written); setError(previousError ?? null); },
    };
    this.session.set(session);
    return session;
  }

  finish(cancel = false) {
    const session = this.session();
    if (!session) return;
    const tracker = this.tracker()!;
    const key = session.key;
    if (cancel) session.restore();
    else if (tracker.isDraft(key)) this.promote(key);
    else tracker.confirm(key, session.field);
    this.session.set(null);
    this.editor.set(null);
    if (this.inserted()?.key === key) {
      if (tracker.isDraft(key)) tracker.deleteRows([key]);
      this.inserted.set(null);
    }
  }
}
