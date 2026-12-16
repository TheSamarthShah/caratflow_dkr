import { Signal, Type } from '@angular/core';
import { ValidationError } from '../engine/field-validation';
import { WriteResult } from '../engine/normalize';
import { FieldDef, FieldState, InputSource, Option } from '../models/field';
import { GridQuery } from '../models/filter';
import { FieldMessage } from '../models/message';
import { SaveObj } from '../models/save-obj.model';

/**
 * Everything an editor component gets, and its ONLY input:
 *   readonly ctx = input.required<CfFieldContext>();
 * Built-in and app editors use the same contract, so custom ones get no special treatment.
 * Writes go through `set()` / `setMany()`, i.e. the host's single write path.
 */
export interface CfFieldContext {
  variant: 'form' | 'cell';
  cancel(): void;
  def: FieldDef;
  value: Signal<unknown>;
  state: Signal<FieldState>;
  error: Signal<string | null>;   // already resolved to text
  source: Signal<InputSource | null>;
  /** The whole current row/form value: for editors that depend on other fields (lookup params, display text). */
  row: Signal<Readonly<Record<string, unknown>>>;
  set(value: unknown, source?: InputSource): WriteResult;
  /** Several fields in ONE write (a lookup pick fills the id and every mapped field together). */
  setMany(patch: Readonly<Record<string, unknown>>, source?: InputSource): WriteResult;
  /**
   * An error only the editor can know (e.g. LOOKUP_NOT_FOUND for unresolved text). It counts as a client
   * validation error, so it blocks submit(). Pass null to clear it.
   */
  setError(error: ValidationError | null): void;
  /** Resolved label of another field (e.g. "Select Metal first"). */
  labelOf(field: string): string;
  touch(): void;
  next(direction?: 1 | -1): void; // Enter / Shift+Enter (past the last field the host emits exitEnd)
  /**
   * Form variant: ids of the elements cf-form renders around the editor. The editor puts `input` on its
   * main control and points `aria-describedby` at `message` (the hint or error line). Absent in grid cells.
   */
  ids?: { input: string; label: string; message: string };
  /** The machine source (AI, scale, barcode) of a value no person has confirmed yet, else null. */
  marker?: Signal<MachineSource | null>;
  /** A person accepts the machine-filled value (removes the marker). */
  confirm?(): void;
  /**
   * Cell only: how the editor was opened by the keyboard. `text` holds the printable key that opened it plus
   * every key typed before it was ready (a barcode scan is a fast burst), so the editor STARTS with that text
   * instead of the stored value (Excel). `key` is the opening key ('5', 'F2'): cf-lookup opens its dialog on
   * the lookup shortcut. Read it when the editor first renders (computed / linkedSignal / ngOnInit), not later.
   */
  readonly start?: CfEditStart;
  /** Uncommitted text the editor reported through claim() ('' = none). Hosts block Save and leave Enter to it. */
  pending: Signal<string>;
  /** Commit the pending text now (Tab, an Enter queued during a scan), without moving. True once the value is final. */
  flush(): Promise<boolean>;
  /** An editor with text that is not a value yet (cf-lookup) hands its pending text and its commit here, once. */
  claim(hooks: CfEditorHooks): void;
}

export interface CfEditStart {
  key: string;
  text: string;
}

export interface CfEditorHooks {
  pending?: Signal<string>;
  flush?: () => boolean | Promise<boolean>;
}

/** Sources whose values stay marked until a person confirms them. */
export type MachineSource = Extract<InputSource, 'ai' | 'scale' | 'barcode'>;

/** Loads an editor component. Lazy: `() => import('./weight-editor').then(m => m.WeightEditor)`; eager: `() => TextEditor`. */
export type CfEditorLoader = () => Type<unknown> | Promise<Type<unknown>>;

/** Display text for a value in read cells and Detail mode. `row` lets a lookup show its display field, not the id. */
export type CfFormatter = (value: unknown, def: FieldDef, row?: Readonly<Record<string, unknown>>) => string;

/** Options loaded by name, e.g. `options: { source: 'branches' }`. A Promise, so the library needs no RxJS. */
export type CfOptionSource = (params?: Record<string, string>) => Promise<readonly Option[]>;

/**
 * OPTIONAL template-side contract (docs §5). Components never see it: cf-form and cf-grid never load
 * or save. A screen template MAY take one as an input so one master template works for every entity.
 */
export interface CfDataSource<T> {
  list(query: GridQuery): Promise<{ rows: T[]; total: number }>;
  get(key: unknown): Promise<T>;
  save(changes: SaveObj<T>): Promise<SaveOutcome>;
}

export interface SaveOutcome {
  ok: boolean;
  messages: FieldMessage[];       // the template routes these to its parts (CfScreenParts.routeMessages)
  insertedKeys?: unknown[];
  rowVersions?: Record<string, number>;   // key → new integer rowVersion (server's row_version, D4)
}
