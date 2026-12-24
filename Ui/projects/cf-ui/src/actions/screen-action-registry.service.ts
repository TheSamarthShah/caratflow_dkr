import { DOCUMENT } from '@angular/common';
import { DestroyRef, ErrorHandler, Injectable, computed, inject, signal } from '@angular/core';
import {
  RegisterOptions,
  RunResult,
  RunSource,
  ScreenAction,
  ScreenActionInfo,
  firesWhileTyping,
  isTypingTarget,
  normalizeShortcut,
  shortcutFromEvent,
} from './screen-action';

interface Scope {
  readonly token: symbol;
  readonly modal: boolean;
  readonly actions: readonly ScreenAction[];
  /** canonical shortcut → action, built once at registration */
  readonly shortcuts: ReadonlyMap<string, ScreenAction>;
}

/**
 * One place for screen-level commands. Screens register their actions; ONE document
 * keydown listener dispatches shortcuts; buttons and a future AI adapter call run(id).
 *
 * Scopes stack in registration order (screen → embedded grid → dialog). Lookups go
 * top-down, so the most recently opened scope wins a shortcut/id clash, and a modal
 * scope hides everything beneath it.
 *
 * Re-entrancy guard: while an action's run() promise is pending, it won't start again.
 * A held-down Ctrl+S (key repeat) or a double-tapped F9 can't post the same bill twice.
 * The server must still be idempotent; this just stops the obvious double submit.
 */
/**
 * How long a key counts as held after its last key-down when no key-up came. Longer than the longest delay before a
 * held key starts repeating (Windows: about 1 s), so the first repeat is never taken for a new press; short enough that
 * a lost key-up never leaves a key dead for long.
 */
const HELD_LAPSE_MS = 2_000;

@Injectable({ providedIn: 'root' })
export class ScreenActionRegistry {
  private readonly errorHandler = inject(ErrorHandler);
  /**
   * Keys down now (by `event.code`, the physical key) → time of their last key-down. Filled in the CAPTURE phase, so a
   * component that handles the key first can't hide it. A key-up removes it; so does losing the window or the tab,
   * because the key-up then goes elsewhere. The 2 s lapse covers every other lost key-up.
   */
  private readonly down = new Map<string, number>();
  /** The keydown being handled was of a key already held (set in capture, read in bubble). */
  private readonly held = new WeakSet<KeyboardEvent>();
  private readonly scopes = signal<readonly Scope[]>([]);
  private readonly runningIds = signal<ReadonlySet<string>>(new Set());

  /** Scopes the user can currently reach: from the top down to (and including) the first modal one. */
  private readonly reachable = computed(() => {
    const all = this.scopes();
    const result: Scope[] = [];
    for (let i = all.length - 1; i >= 0; i--) {
      result.push(all[i]);
      if (all[i].modal) break;
    }
    return result; // top-most first
  });

  /** Reachable actions, top-most scope first, deduplicated by id (an upper scope shadows a lower one). */
  readonly actions = computed<readonly ScreenAction[]>(() => {
    const seen = new Set<string>();
    const result: ScreenAction[] = [];
    for (const scope of this.reachable()) {
      for (const a of scope.actions) {
        if (!seen.has(a.id)) {
          seen.add(a.id);
          result.push(a);
        }
      }
    }
    return result;
  });

  constructor() {
    const doc = inject(DOCUMENT);
    const onKeydown = (e: KeyboardEvent) => this.handleKeydown(e);
    // Bubble phase on purpose: a focused component (mat-select, autocomplete, a field's F2 lookup)
    // that handles a key calls preventDefault() first, and we then leave it alone.
    doc.addEventListener('keydown', onKeydown);
    const onDown = (e: KeyboardEvent) => this.trackDown(e);
    const onUp = (e: KeyboardEvent) => this.down.delete(keyOf(e));
    const forget = () => this.down.clear();
    const onVisibility = () => { if (doc.visibilityState === 'hidden') forget(); };
    const view = doc.defaultView;
    doc.addEventListener('keydown', onDown, true);
    doc.addEventListener('keyup', onUp, true);
    doc.addEventListener('visibilitychange', onVisibility);
    view?.addEventListener('blur', forget);
    // DestroyRef: Angular's hook to run cleanup when this injector is destroyed (here: app/TestBed teardown).
    inject(DestroyRef).onDestroy(() => {
      doc.removeEventListener('keydown', onKeydown);
      doc.removeEventListener('keydown', onDown, true);
      doc.removeEventListener('keyup', onUp, true);
      doc.removeEventListener('visibilitychange', onVisibility);
      view?.removeEventListener('blur', forget);
    });
  }

  /**
   * Register a scope of actions. Returns the unregister function.
   * In a component, pass its DestroyRef to unregister automatically:
   *   registry.register([...], { destroyRef: inject(DestroyRef) })
   */
  register(actions: readonly ScreenAction[], options: RegisterOptions & { destroyRef?: DestroyRef } = {}): () => void {
    const ids = new Set<string>();
    const shortcuts = new Map<string, ScreenAction>();
    for (const a of actions) {
      if (ids.has(a.id)) throw new Error(`Duplicate action id '${a.id}' in one registration`);
      ids.add(a.id);
      for (const shortcut of typeof a.shortcut === 'string' ? [a.shortcut] : (a.shortcut ?? [])) {
        const key = normalizeShortcut(shortcut);
        const clash = shortcuts.get(key);
        if (clash && clash !== a) throw new Error(`Shortcut '${shortcut}' is used by both '${clash.id}' and '${a.id}'`);
        shortcuts.set(key, a);
      }
    }

    const scope: Scope = { token: Symbol('scope'), modal: !!options.modal, actions: [...actions], shortcuts };
    this.scopes.update((list) => [...list, scope]);

    let done = false;
    const unregister = () => {
      if (done) return;
      done = true;
      // Remove by identity, not "pop": a dialog closing out of order must not drop someone else's scope.
      this.scopes.update((list) => list.filter((s) => s.token !== scope.token));
    };
    options.destroyRef?.onDestroy(unregister);
    return unregister;
  }

  /** JSON-safe snapshot of what can be run right now (for describe() and a future AI adapter). */
  list(): ScreenActionInfo[] {
    const running = this.runningIds();
    return this.actions().map((a) => ({
      id: a.id,
      label: a.label,
      shortcut: a.shortcut,
      enabled: a.enabled(),
      running: running.has(a.id),
      allowAi: !!a.allowAi,
    }));
  }

  isRunning(id: string): boolean {
    return this.runningIds().has(id);
  }

  /**
   * Run an action by id, checking the same rules for every caller.
   * Business rules stay inside the action itself (e.g. save → FormEngine.submit()).
   * Errors thrown by the action propagate to the caller.
   */
  async run(id: string, source: RunSource = 'user'): Promise<RunResult> {
    const action = this.actions().find((a) => a.id === id);
    if (!action) return { ok: false, reason: 'unknownAction' };
    if (source === 'ai' && !action.allowAi) return { ok: false, reason: 'notAllowedForAi' };
    return this.execute(action);
  }

  private async execute(action: ScreenAction): Promise<RunResult> {
    if (!action.enabled()) return { ok: false, reason: 'disabled' };
    if (this.runningIds().has(action.id)) return { ok: false, reason: 'running' };

    this.setRunning(action.id, true);
    try {
      await action.run();
      return { ok: true };
    } finally {
      this.setRunning(action.id, false);
    }
  }

  private handleKeydown(e: KeyboardEvent): void {
    if (e.defaultPrevented || e.isComposing) return;
    const combo = shortcutFromEvent(e);
    const action = this.findByShortcut(combo);
    if (!action) return;
    if (isTypingTarget(e.target) && !firesWhileTyping(combo)) return;

    // Claim the key even if we won't run: a disabled Save must not fall through to the browser's "Save page" (or Print, or Help on F1).
    e.preventDefault();
    if (e.repeat) return; // holding the key down must not fire it again and again
    // Repeats without the flag look like presses; a second press that commits waits for the key to be let go.
    if (action.releaseFirst && this.held.has(e)) return;

    this.execute(action).catch((err) => this.errorHandler.handleError(err));
  }

  private trackDown(e: KeyboardEvent): void {
    const key = keyOf(e);
    const now = Date.now();
    const last = this.down.get(key);
    if (last !== undefined && now - last < HELD_LAPSE_MS) this.held.add(e);
    this.down.set(key, now);
  }

  private findByShortcut(combo: string): ScreenAction | undefined {
    for (const scope of this.reachable()) {
      const hit = scope.shortcuts.get(combo);
      if (hit) return hit;
    }
    return undefined;
  }

  private setRunning(id: string, on: boolean): void {
    this.runningIds.update((set) => {
      const next = new Set(set);
      if (on) next.add(id);
      else next.delete(id);
      return next;
    });
  }
}

/** The physical key (F9, KeyS); `key` for synthetic events without a code. */
function keyOf(e: KeyboardEvent): string {
  return e.code || e.key;
}
