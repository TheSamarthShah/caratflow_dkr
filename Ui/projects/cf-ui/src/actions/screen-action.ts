import { Signal } from '@angular/core';
import { InputSource } from '@cf/ui/core';

/** A screen-level command (save, add row, print, …). Buttons, keyboard and AI all run it the same way. */
export interface ScreenAction {
  /** Stable id, e.g. 'save', 'addRow'. Also rendered as data-cf-action. */
  id: string;
  /** Message code for the caption, resolved through | msg. */
  label: string;
  /** e.g. 'Ctrl+S', or several: ['Ctrl+S', 'F10'] (see CF_KEYMAP). Case and modifier order don't matter. */
  shortcut?: string | readonly string[];
  enabled: Signal<boolean>;
  run: () => void | Promise<unknown>;
  /** Opt-in: may an AI agent run this? Default false, so a new "Delete" or "Post to ledger"
   *  button is never AI-runnable by accident. Data entry goes through the engine instead. */
  allowAi?: boolean;
  /**
   * Its shortcut fires only on a FRESH press: a key-down of that key while it is still held is ignored, also when the
   * browser does not flag it as a repeat (remote desktop, some USB keyboards and scanner wedges send plain key-downs).
   * For a second press that commits something (post, void, closing a count) after a first press of the same key opened
   * the question. A click or `run(id)` is a deliberate action of its own and is not held back. See the registry.
   */
  releaseFirst?: boolean;
}

/** Plain snapshot for describe()/AI: no functions, no signals, JSON-safe. */
export interface ScreenActionInfo {
  id: string;
  label: string;
  shortcut?: string | readonly string[];
  enabled: boolean;
  running: boolean;
  allowAi: boolean;
}

export type RunRejectReason = 'unknownAction' | 'disabled' | 'running' | 'notAllowedForAi';
export type RunResult = { ok: true } | { ok: false; reason: RunRejectReason };

export interface RegisterOptions {
  /** A modal scope (dialog) hides every scope below it: Ctrl+S in a lookup dialog
   *  must not save the bill underneath. */
  modal?: boolean;
}

export type RunSource = Extract<InputSource, 'user' | 'ai'>;

// ---------------- shortcuts ----------------

const MODIFIER_ORDER = ['ctrl', 'alt', 'shift', 'meta'] as const;
const ALIASES: Record<string, string> = {
  control: 'ctrl', cmd: 'meta', command: 'meta', win: 'meta', option: 'alt',
  esc: 'escape', del: 'delete', ins: 'insert', return: 'enter', space: ' ', spacebar: ' ',
};

/** 'Shift+ctrl+S' → 'ctrl+shift+s'. One canonical form so registration and keydown compare as strings. */
export function normalizeShortcut(shortcut: string): string {
  const parts = shortcut.toLowerCase().split('+').map((p) => p.trim()).map((p) => ALIASES[p] ?? p);
  // 'Ctrl++' (plus key) splits into ['ctrl', '', '']: keep the plus.
  const key = parts.at(-1) === '' ? '+' : parts.at(-1)!;
  const mods = new Set(parts.slice(0, -1).filter((p) => p !== ''));
  for (const m of mods) {
    if (!(MODIFIER_ORDER as readonly string[]).includes(m)) throw new Error(`Unknown modifier '${m}' in shortcut '${shortcut}'`);
  }
  if (!key) throw new Error(`Shortcut '${shortcut}' has no key`);
  return [...MODIFIER_ORDER.filter((m) => mods.has(m)), key].join('+');
}

/** The canonical shortcut a keydown represents. Uses event.code for letters/digits so
 *  Shift+1 is 'shift+1' (not '!') and Alt+N on a Mac is 'alt+n' (not '˜'). */
export function shortcutFromEvent(e: KeyboardEvent): string {
  let key: string;
  if (/^Key[A-Z]$/.test(e.code)) key = e.code.slice(3).toLowerCase();
  else if (/^Digit\d$/.test(e.code)) key = e.code.slice(5);
  else key = ALIASES[e.key.toLowerCase()] ?? e.key.toLowerCase();
  const mods = MODIFIER_ORDER.filter((m) => e[`${m}Key`]);
  return [...mods, key].join('+');
}

/** While the user is typing in a field, a shortcut only fires if it can't be ordinary typing:
 *  it uses Ctrl/Alt/Meta, or it is a function key (F1–F24). Plain 'n' or 'Delete' types/deletes text. */
export function firesWhileTyping(canonical: string): boolean {
  const parts = canonical.split('+');
  const key = parts.at(-1)!;
  return parts.some((p) => p === 'ctrl' || p === 'alt' || p === 'meta') || /^f([1-9]|1\d|2[0-4])$/.test(key);
}

export function isTypingTarget(target: EventTarget | null): boolean {
  if (!(target instanceof HTMLElement)) return false;
  if (target.isContentEditable) return true;
  if (target instanceof HTMLTextAreaElement || target instanceof HTMLSelectElement) return true;
  if (target instanceof HTMLInputElement) {
    return !['button', 'checkbox', 'radio', 'submit', 'reset', 'file', 'image', 'range', 'color'].includes(target.type);
  }
  return false;
}
