import { computed, linkedSignal, signal, Signal, WritableSignal } from '@angular/core';
import { EntityDef, FieldDef, FieldState, FieldType, InputSource, LockReason, Mode } from '../models/field';
import { FormLayout, layoutFieldNames } from '../models/layout';
import { FieldMessage } from '../models/message';
import {
  applyCalculations,
  buildCalculationGraph,
  CalculationGraph,
  EMPTY_CALCULATION_GRAPH,
} from './calculation-graph';
import { resolveFieldState } from './field-state';
import { unknownValidators, validateValue, ValidationError, ValidatorMap } from './field-validation';
import { cloneDefault, normalizeInput, RejectedWrite, staticOptions, TRUSTED_SOURCES, WriteResult } from './normalize';
import { valuesEqual } from './values';

export interface FormEngineConfig {
  entity: Signal<EntityDef>;
  /** Enter order follows the layout (section order, then field order). Without one: entity field order. */
  layout?: Signal<FormLayout | null | undefined>;
  /** Owned by the SCREEN. The engine reads it and never changes it. */
  mode: Signal<Mode>;
  /**
   * The engine WRITES into this signal. Pass the component's `value = model(...)`.
   * A ModelSignal is a WritableSignal, so every write (keyboard or AI) reaches the parent through two-way binding.
   */
  value: WritableSignal<Record<string, unknown>>;
  /** Baseline for "modified" highlighting in Edit mode, and the source record for Copy. */
  initial: Signal<Record<string, unknown>>;
  messages?: Signal<readonly FieldMessage[]>;
  /** Named validators from the registry (`provideCfValidators`). */
  validators?: ValidatorMap;
  /** Where errors thrown by onChange handlers go. Default: console.error. Wire CF_ERROR_LOGGER here. */
  logError?: (error: unknown, context: string) => void;
}

/** What the template should show under a field, if anything. */
export type FieldError =
  | { kind: 'client'; error: ValidationError }
  | { kind: 'server'; message: FieldMessage };

export interface FieldChange {
  field: string;
  value: unknown;
  /** The whole record after the write (calculations included). */
  values: Readonly<Record<string, unknown>>;
  /** Who wrote it. Calculated targets report 'system'. */
  source: InputSource;
}
export type FieldChangeHandler = (change: FieldChange) => void;

/** Machine-readable snapshot of one field, for AI agents / WebMCP tools / debugging. */
export interface FieldDescriptor {
  field: string;
  label: string;
  type: FieldType;
  value: unknown;
  editable: boolean;
  required: boolean;
  reason: LockReason | null;
  source: InputSource | null;
  error: string | null;
  formula?: string;
  options?: { code: string | number | boolean; label: string }[];
  constraints: { maxLength?: number; min?: number; max?: number; precision?: number; scale?: number };
}

export interface FormDescription {
  mode: Mode;
  isValid: boolean;
  modifiedFields: string[];
  fields: FieldDescriptor[];
}

export type TextResolver = (code: string, params?: Record<string, unknown>) => string;

/**
 * Framework-light form brain: field state, validation, calculations, dirty tracking,
 * server-error mapping, keyboard order and an AI-readable description, all as signals.
 *
 * It has no template and no DOM access, so it is unit-testable in plain Vitest and can
 * drive cf-form today, a Signal Forms schema later, or a headless AI agent.
 *
 * `computed()` is a memoized derived signal: it recalculates only when a signal it read
 * last time changes, and only when someone reads it (lazy).
 */
export class FormEngine {
  private readonly handlers = new Map<string, Set<FieldChangeHandler>>();

  constructor(private readonly cfg: FormEngineConfig) {}

  private readonly fields = computed(() => this.cfg.entity().fields);
  private readonly fieldMap = computed(() => new Map(this.fields().map((f) => [f.name, f] as const)));

  /** Calculation graph + any configuration error (bad formula, unknown field, cycle). */
  private readonly calculation = computed<{ graph: CalculationGraph; error: Error | null }>(() => {
    try {
      return { graph: buildCalculationGraph(this.fields()), error: null };
    } catch (e) {
      return { graph: EMPTY_CALCULATION_GRAPH, error: e as Error };
    }
  });

  /** Non-null means the metadata is broken. The component should report it via CF_ERROR_LOGGER. */
  readonly configError = computed(() => this.calculation().error);
  readonly configWarnings = computed<readonly string[]>(() => [
    ...this.calculation().graph.warnings,
    ...unknownValidators(this.fields(), this.cfg.validators ?? {}).map((v) => `Unknown validator ${v}`),
  ]);

  readonly fieldStates = computed<ReadonlyMap<string, FieldState>>(() => {
    const mode = this.cfg.mode();
    const values = this.cfg.value();
    return new Map(this.fields().map((def) => [def.name, resolveFieldState(def, mode, values)]));
  });

  /** Errors reported by editors themselves (setEditorError). Cleared by reset(). */
  private readonly editorErrors = signal<ReadonlyMap<string, ValidationError>>(new Map());

  /** All current client-side errors (whether or not they are shown yet). Hidden fields are never validated. */
  readonly clientErrors = computed<ReadonlyMap<string, ValidationError>>(() => {
    const errors = new Map<string, ValidationError>();
    if (this.cfg.mode() === 'Detail') return errors;
    const editorErrors = this.editorErrors();
    const states = this.fieldStates();
    const value = this.cfg.value();
    const validators = this.cfg.validators ?? {};
    for (const def of this.fields()) {
      const state = states.get(def.name)!;
      if (!state.visible) continue;
      // The editor's own error wins: "not found" explains more than "required" for typed-but-unresolved text.
      const error = editorErrors.get(def.name) ?? validateValue(def, value[def.name], state.required, validators);
      if (error) errors.set(def.name, error);
    }
    return errors;
  });

  readonly isValid = computed(() => this.clientErrors().size === 0);

  private readonly touched = signal<ReadonlySet<string>>(new Set());
  readonly submitAttempted = signal(false);

  private readonly sourceMap = signal<Readonly<Record<string, InputSource>>>({});
  /** Who last wrote each field. Use it to highlight AI/scale-filled values until a human confirms. */
  readonly sources = this.sourceMap.asReadonly();

  /**
   * Fields edited since the latest server response.
   * `linkedSignal` is a writable signal that RESETS whenever its `source` changes: new
   * messages arrive → the set empties automatically, with no effect() needed.
   */
  private readonly editedSinceServer = linkedSignal<readonly FieldMessage[], ReadonlySet<string>>({
    source: () => this.cfg.messages?.() ?? [],
    computation: () => new Set<string>(),
  });

  /** INLINE server messages mapped to fields (matches `field` against name OR serverName, case-insensitive). */
  readonly serverErrors = computed<ReadonlyMap<string, FieldMessage>>(() => {
    const result = new Map<string, FieldMessage>();
    const messages = this.cfg.messages?.() ?? [];
    if (!messages.length) return result;

    const byName = new Map<string, string>();
    for (const def of this.fields()) {
      byName.set(def.name.toLowerCase(), def.name);
      if (def.serverName) byName.set(def.serverName.toLowerCase(), def.name);
    }
    const edited = this.editedSinceServer();
    for (const msg of messages) {
      if (msg.displayType !== 'INLINE' || !msg.field) continue;
      const field = byName.get(msg.field.toLowerCase());
      if (field && !edited.has(field) && !result.has(field)) result.set(field, msg);
    }
    return result;
  });

  /** The value right after the last reset(): what "dirty" compares against, in every mode. */
  private readonly baseline = signal<Readonly<Record<string, unknown>>>({});

  /** Any entity field changed since the last reset (unsaved-changes guard, draft autosave). */
  readonly dirty = computed(() => {
    const base = this.baseline();
    const value = this.cfg.value();
    return this.fields().some((f) => !valuesEqual(value[f.name] ?? null, base[f.name] ?? null));
  });

  /** Fields whose value differs from `initial`. Only meaningful in Edit mode. */
  readonly modifiedFields = computed<ReadonlySet<string>>(() => {
    if (this.cfg.mode() !== 'Edit') return new Set();
    const initial = this.cfg.initial();
    const value = this.cfg.value();
    return new Set(this.fields().filter((f) => !valuesEqual(value[f.name], initial[f.name])).map((f) => f.name));
  });

  /**
   * Enter-key order: editable fields in layout order (section order, then field order),
   * which is also DOM and visual order. Without a layout: entity field order.
   */
  readonly focusOrder = computed<readonly string[]>(() => {
    const states = this.fieldStates();
    const layout = this.cfg.layout?.();
    const names = layout ? layoutFieldNames(layout) : this.fields().map((f) => f.name);
    return names.filter((name) => states.get(name)?.editable);
  });

  // ---------------------------------------------------------------- queries

  stateOf(field: string): FieldState | undefined {
    return this.fieldStates().get(field);
  }

  isTouched(field: string): boolean {
    return this.touched().has(field);
  }

  /**
   * The error to SHOW for a field. Server errors always show; client errors only after
   * the field was touched or a submit was attempted (no red fields on a fresh form).
   */
  errorFor(field: string): FieldError | null {
    const server = this.serverErrors().get(field);
    if (server) return { kind: 'server', message: server };
    const client = this.clientErrors().get(field);
    if (client && (this.submitAttempted() || this.touched().has(field))) return { kind: 'client', error: client };
    return null;
  }

  /** Next/previous field for Enter / Shift+Enter. null = past the end (focus the submit button). */
  nextFocusField(current: string | null, direction: 1 | -1 = 1): string | null {
    const order = this.focusOrder();
    if (!order.length) return null;
    const index = current === null ? -1 : order.indexOf(current);
    if (index === -1) return direction === 1 ? order[0] : order[order.length - 1];
    return order[index + direction] ?? null;
  }

  // ---------------------------------------------------------------- commands

  setField(field: string, raw: unknown, source: InputSource = 'user'): WriteResult {
    return this.setFields({ [field]: raw }, source);
  }

  /**
   * THE single write path. Keyboard, AI, weighing scale, barcode and lookups all call this,
   * so normalization, editability, calculations, change handlers and source tagging can't be bypassed.
   * Partial success is allowed: accepted fields are written, refused ones are reported.
   */
  setFields(patch: Readonly<Record<string, unknown>>, source: InputSource = 'user'): WriteResult {
    const defs = this.fieldMap();
    const states = this.fieldStates();
    const trusted = TRUSTED_SOURCES.has(source);
    const accepted: Record<string, unknown> = {};
    const rejected: RejectedWrite[] = [];

    for (const [field, raw] of Object.entries(patch)) {
      const def = defs.get(field);
      if (!def) {
        // Trusted lookups may fill non-field keys; others may not.
        if (trusted) accepted[field] = raw;
        else rejected.push({ field, reason: 'unknownField' });
        continue;
      }
      const state = states.get(field)!;
      if (!trusted && !state.editable) {
        rejected.push({ field, reason: state.reason ?? 'access' });
        continue;
      }
      accepted[field] = normalizeInput(def, raw);
    }

    const fields = Object.keys(accepted);
    if (!fields.length) return { ok: rejected.length === 0, changed: [], rejected };

    const merged = { ...this.cfg.value(), ...accepted };
    const { values, changedTargets } = applyCalculations(this.calculation().graph, merged, fields);
    this.cfg.value.set(values);

    const changed = [...fields, ...changedTargets];
    this.touched.update((set) => new Set([...set, ...fields]));
    this.editedSinceServer.update((set) => new Set([...set, ...changed]));
    this.sourceMap.update((map) => {
      const next = { ...map };
      for (const f of fields) next[f] = source;
      for (const t of changedTargets) next[t] = 'system'; // derived values
      return next;
    });

    for (const f of fields) this.emit({ field: f, value: values[f], values, source });
    for (const t of changedTargets) this.emit({ field: t, value: values[t], values, source: 'system' });
    return { ok: rejected.length === 0, changed, rejected };
  }

  /**
   * Subscribe to changes of one field, from EVERY source (keyboard, AI, scale, lookup, calculation).
   * Pass '*' to hear every field. Returns the unsubscribe function.
   * Behaviour lives here, in the screen, so definitions stay plain JSON.
   */
  onChange(field: string, handler: FieldChangeHandler): () => void {
    let set = this.handlers.get(field);
    if (!set) this.handlers.set(field, (set = new Set()));
    set.add(handler);
    return () => set.delete(handler);
  }

  /** A human accepts the current value: its source becomes 'user' (clears the AI/scale marker). */
  confirm(field: string): void {
    const current = this.sourceMap()[field];
    if (current === undefined || current === 'user') return;
    this.sourceMap.update((map) => ({ ...map, [field]: 'user' }));
  }

  /**
   * An error only the editor can know (cf-lookup: unresolved text → LOOKUP_NOT_FOUND).
   * It joins the client errors, so it blocks submit() and shows after touch/submit like any other.
   */
  setEditorError(field: string, error: ValidationError | null): void {
    const current = this.editorErrors().get(field) ?? null;
    if (current === error || (current && error && current.code === error.code)) return;
    this.editorErrors.update((map) => {
      const next = new Map(map);
      if (error) next.set(field, error);
      else next.delete(field);
      return next;
    });
  }

  markTouched(field: string): void {
    if (!this.touched().has(field)) this.touched.update((set) => new Set([...set, field]));
  }

  /** Call on submit. Reveals all client errors and returns whether the form may be sent. */
  submit(): boolean {
    this.submitAttempted.set(true);
    return this.isValid();
  }

  /**
   * Builds the starting value for the current mode and clears interaction state.
   *  Add   : `defaults.add` for every field, then any provided prefill (e.g. a branch id)
   *  Copy  : entity fields only, per `defaults.copy` (default 'keep'). Keys of both kinds and the
   *          row key are cleared, and the row version is dropped, so a copy can never update the original.
   *  Edit / Detail : data as-is (calculations NOT re-run: stored values are the server's truth)
   */
  reset(data: Readonly<Record<string, unknown>> = this.cfg.initial()): void {
    const mode = this.cfg.mode();
    const entity = this.cfg.entity();
    let next: Record<string, unknown>;

    if (mode === 'Add') {
      next = Object.fromEntries(entity.fields.map((f) => [f.name, cloneDefault(f.defaults?.add ?? null)]));
      for (const [k, v] of Object.entries(data)) if (v !== undefined && v !== null) next[k] = v;
    } else if (mode === 'Copy') {
      next = {};
      for (const def of entity.fields) {
        if (def.name === entity.rowVersion) continue;
        next[def.name] = copyValue(def, data, entity);
      }
    } else {
      next = { ...data };
    }

    if (mode === 'Add' || mode === 'Copy') {
      next = applyCalculations(this.calculation().graph, next).values;
    }

    this.cfg.value.set(next);
    this.baseline.set(next);
    this.editorErrors.set(new Map());
    this.touched.set(new Set());
    this.submitAttempted.set(false);
    this.sourceMap.set({});
  }

  /**
   * AI-facing snapshot of the visible form: labels, values, constraints, errors and WHY fields are locked.
   * Pass the CF_TEXT_RESOLVER function so labels/errors are human text, not codes.
   */
  describe(resolveText: TextResolver = (code) => code): FormDescription {
    const states = this.fieldStates();
    const value = this.cfg.value();
    const sources = this.sourceMap();
    const fields: FieldDescriptor[] = [];

    for (const def of this.fields()) {
      const state = states.get(def.name)!;
      if (!state.visible) continue;
      const shown = this.errorFor(def.name) ?? toFieldError(this.clientErrors().get(def.name));
      fields.push({
        field: def.name,
        label: resolveText(def.label),
        type: def.type,
        value: value[def.name] ?? null,
        editable: state.editable,
        required: state.required,
        reason: state.reason,
        source: sources[def.name] ?? null,
        error: shown
          ? shown.kind === 'server'
            ? shown.message.text
            : resolveText(shown.error.code, shown.error.params)
          : null,
        formula: def.formula,
        options: staticOptions(def)?.map((o) => ({ code: o.code, label: resolveText(o.label) })),
        constraints: { maxLength: def.maxLength, min: def.min, max: def.max, precision: def.precision, scale: def.scale },
      });
    }

    return { mode: this.cfg.mode(), isValid: this.isValid(), modifiedFields: [...this.modifiedFields()], fields };
  }

  private emit(change: FieldChange): void {
    const handlers = [...(this.handlers.get(change.field) ?? []), ...(this.handlers.get('*') ?? [])];
    for (const handler of handlers) {
      // One failing handler must not stop the others or undo a write that already happened.
      try {
        handler(change);
      } catch (e) {
        (this.cfg.logError ?? ((err, ctx) => console.error(ctx, err)))(e, `FormEngine.onChange(${change.field})`);
      }
    }
  }
}

function toFieldError(error: ValidationError | undefined): FieldError | null {
  return error ? { kind: 'client', error } : null;
}

/** Copy policy for one field. Keys and the row key are always cleared. */
export function copyValue(def: FieldDef, data: Readonly<Record<string, unknown>>, entity: EntityDef): unknown {
  if (def.key || def.name === entity.rowKey) return null;
  const policy = def.defaults?.copy ?? 'keep';
  if (policy === 'clear') return null;
  if (policy === 'keep') return cloneDefault(data[def.name] ?? null);
  return cloneDefault(policy.value);
}
