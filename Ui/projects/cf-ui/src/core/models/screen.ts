import { Signal } from '@angular/core';
import type { RowKey } from '../engine/grid-change-tracker';
import type { WriteResult } from '../engine/normalize';
import { InputSource } from './field';
import { FieldMessage } from './message';
import { SaveObj } from './save-obj.model';

/**
 * Public contracts of screen parts (docs/cf-ui-design.md §6, §6a).
 *
 * Components (cf-form, cf-grid) are PRESENTERS: they never load or save. The screen TEMPLATE that
 * hosts them reads each part through `viewChild` and this small surface, and does all the coordination
 * (mode, saving, totals across parts, routing server messages, focus between parts).
 */

/** One error, ready for a screen-level error summary. */
export interface CfPartError {
  field: string;
  /** Resolved label text. */
  label: string;
  /** Resolved message text. */
  text: string;
  /** Grid parts: the row the error belongs to. */
  rowKey?: RowKey;
}

/** What every part (form, grid, …) offers its template. */
export interface CfPart {
  readonly valid: Signal<boolean>;
  /** Changed since it was last loaded/reset (drives the unsaved-changes guard and draft autosave). */
  readonly dirty: Signal<boolean>;
  /** Errors currently SHOWN (after touch/submit, plus server errors), in Enter order. */
  readonly errors: Signal<readonly CfPartError[]>;
  /** AI-facing snapshot (labels, values, locks, errors). */
  describe(): unknown;
  /** Reveals every error; returns whether the part may be sent. The Save action calls it on every part. */
  submit(): boolean;
  /**
   * Resolves typed text that is not a value yet (a lookup, also inside an open grid cell) before Save, Search or F9.
   * False: something could not be resolved; the part has put the cursor there, with its message. Optional: a part
   * that never holds such text needs none (CfScreenParts.flushAll skips it).
   */
  flush?(): Promise<boolean>;
  focusFirst(): boolean;
  focusLast(): boolean;
}

/** cf-form's public surface. */
export interface CfFormApi extends CfPart {
  /** The current value (cf-form's `value` model). */
  readonly value: Signal<Readonly<Record<string, unknown>>>;
  /** Fields that differ from `initial` (Edit mode). */
  readonly modified: Signal<ReadonlySet<string>>;
  /** Write through the form's single write path, e.g. `set({ totalFineWt }, 'system')`. */
  set(patch: Readonly<Record<string, unknown>>, source?: InputSource): WriteResult;
  focusField(name: string): boolean;
}

/** cf-grid's public surface, shared by read-only lists and document lines. */
export interface CfGridApi<T extends Record<string, unknown> = Record<string, unknown>> extends CfPart {
  readonly saveObj: Signal<SaveObj<T>>;
  /** Current rows (edits and calculations included). */
  readonly rows: Signal<readonly T[]>;
  /** Merged client and server errors keyed by cellKey(rowKey, field). */
  readonly cellErrors: Signal<ReadonlyMap<string, unknown>>;
  /** After a successful save: replace rows with the server's fresh rows (new keys and row versions). */
  acceptSaved(freshRows: readonly T[]): void;
  setCell(key: RowKey, field: string, value: unknown, source?: InputSource): WriteResult;
  /** Row key of a row object from `saveObj()` (new rows have only a temporary key). */
  keyOf(row: T): RowKey | undefined;
  /** After a failed submit: focus the first cell that shows an error (Enter order). False when there is none. */
  focusFirstError(): boolean;
}

/** A screen template, readable by an AI agent: what is on screen and what it can do. */
export interface CfScreenTemplate {
  describe(): unknown;
  /** ScreenAction ids the template registered (run them through ScreenActionRegistry). */
  readonly actions: readonly string[];
}

/** Server messages after routing: per part, plus the ones for the whole screen (toasts, unknown paths). */
export interface CfRoutedMessages {
  parts: Readonly<Record<string, readonly FieldMessage[]>>;
  screen: readonly FieldMessage[];
}
