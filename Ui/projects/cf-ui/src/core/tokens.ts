import { InjectionToken } from '@angular/core';
import { TextResolver } from './engine/form-engine';

/**
 * Hooks the app plugs in so the library stays app-free.
 *
 * InjectionToken + `factory` with providedIn 'root': the token has a working default,
 * so specs and demos run without wiring. The app overrides it in cf-ui.providers.ts.
 */

/** Turns a text code (+ params) into display text. Default: the code itself. */
export const CF_TEXT_RESOLVER = new InjectionToken<TextResolver>('CF_TEXT_RESOLVER', {
  providedIn: 'root',
  factory: () => (code: string) => code,
});

/** Reports an unexpected error with a short context label. Default: console.error. */
export type CfErrorLogger = (error: unknown, context?: string) => void;

export const CF_ERROR_LOGGER = new InjectionToken<CfErrorLogger>('CF_ERROR_LOGGER', {
  providedIn: 'root',
  factory: () => (error: unknown, context?: string) => console.error(context ?? 'cf-ui', error),
});

/**
 * Keyboard map (docs/cf-ui-design.md §7). Each command lists one or more shortcuts in
 * ScreenAction syntax ('Ctrl+S', 'Shift+Enter', 'F2'). Override the whole map with CF_KEYMAP.
 * Field keys (next / prev) are handled by cf-form and `lookup` by cf-lookup; screen TEMPLATES use the
 * rest for their ScreenActions, e.g. `shortcut: keymap.save`, `shortcut: keymap.nextPart`.
 */
export interface CfKeymap {
  next: readonly string[];
  prev: readonly string[];
  lookup: readonly string[];
  save: readonly string[];
  cancel: readonly string[];
  addRow: readonly string[];
  deleteRow: readonly string[];
  undoDelete: readonly string[];
  /** Next / previous screen part (header → lines → totals). */
  nextPart: readonly string[];
  prevPart: readonly string[];
  /** Jump to part n: index 0 = first part. */
  parts: readonly string[];
  /** Master templates: new record, edit (from Detail), copy, save and start a new one. */
  newRecord: readonly string[];
  editRecord: readonly string[];
  copyRecord: readonly string[];
  saveAndNew: readonly string[];
  /** Report templates: run with the current filters. */
  run: readonly string[];
}

export const DEFAULT_KEYMAP: CfKeymap = {
  next: ['Enter'],
  prev: ['Shift+Enter'],
  lookup: ['F2'],
  save: ['Ctrl+S', 'F10'],
  cancel: ['Escape'],
  addRow: ['Ctrl+Insert'],
  deleteRow: ['Ctrl+Delete'],
  undoDelete: ['Ctrl+Z'],
  nextPart: ['F6'],
  prevPart: ['Shift+F6'],
  parts: ['Alt+1', 'Alt+2', 'Alt+3', 'Alt+4', 'Alt+5', 'Alt+6', 'Alt+7', 'Alt+8', 'Alt+9'],
  newRecord: ['Alt+N'],
  editRecord: ['Alt+E'],
  copyRecord: ['Alt+C'],
  saveAndNew: ['Ctrl+Shift+S'],
  run: ['Ctrl+Enter', 'F9'],
};

export const CF_KEYMAP = new InjectionToken<CfKeymap>('CF_KEYMAP', {
  providedIn: 'root',
  factory: () => DEFAULT_KEYMAP,
});
