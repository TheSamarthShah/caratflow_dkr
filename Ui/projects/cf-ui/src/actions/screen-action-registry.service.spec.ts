import { ErrorHandler, signal } from '@angular/core';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { ScreenAction, firesWhileTyping, normalizeShortcut, shortcutFromEvent } from './screen-action';
import { ScreenActionRegistry } from './screen-action-registry.service';

function action(id: string, extra: Partial<ScreenAction> = {}): ScreenAction {
  return { id, label: id.toUpperCase(), enabled: signal(true), run: vi.fn(), ...extra };
}

/** Dispatch a keydown the way a browser would; returns the event so tests can check defaultPrevented. */
function press(key: string, init: KeyboardEventInit & { target?: EventTarget } = {}): KeyboardEvent {
  const code = /^[a-z]$/i.test(key) ? `Key${key.toUpperCase()}` : /^\d$/.test(key) ? `Digit${key}` : key;
  const e = new KeyboardEvent('keydown', { key, code, bubbles: true, cancelable: true, ...init });
  (init.target ?? document.body).dispatchEvent(e);
  return e;
}

function release(key: string) {
  document.body.dispatchEvent(new KeyboardEvent('keyup', { key, code: key, bubbles: true, cancelable: true }));
}

function deferred() {
  let resolve!: () => void;
  const promise = new Promise<void>((r) => (resolve = r));
  return { promise, resolve };
}

describe('shortcut helpers', () => {
  it.each([
    ['Ctrl+S', 'ctrl+s'],
    ['shift+CTRL+s', 'ctrl+shift+s'],
    ['F9', 'f9'],
    ['Esc', 'escape'],
    ['Cmd+Enter', 'meta+enter'],
    ['Ctrl++', 'ctrl++'],
  ])('normalizes %s → %s', (input, out) => expect(normalizeShortcut(input)).toBe(out));

  it('rejects unknown modifiers', () => {
    expect(() => normalizeShortcut('Hyper+S')).toThrow(/Unknown modifier/);
  });

  it('reads letters and digits from event.code (Shift+1 is not "!")', () => {
    expect(shortcutFromEvent(new KeyboardEvent('keydown', { key: '!', code: 'Digit1', shiftKey: true }))).toBe('shift+1');
    expect(shortcutFromEvent(new KeyboardEvent('keydown', { key: 'S', code: 'KeyS', ctrlKey: true, shiftKey: true }))).toBe('ctrl+shift+s');
    expect(shortcutFromEvent(new KeyboardEvent('keydown', { key: 'F9', code: 'F9' }))).toBe('f9');
  });

  it('only modifier combos and F-keys fire while typing', () => {
    expect(firesWhileTyping('ctrl+s')).toBe(true);
    expect(firesWhileTyping('f9')).toBe(true);
    expect(firesWhileTyping('n')).toBe(false);
    expect(firesWhileTyping('shift+n')).toBe(false);
    expect(firesWhileTyping('delete')).toBe(false);
  });
});

describe('ScreenActionRegistry', () => {
  let registry: ScreenActionRegistry;
  let errorHandler: { handleError: ReturnType<typeof vi.fn> };

  beforeEach(() => {
    errorHandler = { handleError: vi.fn() };
    TestBed.configureTestingModule({ providers: [{ provide: ErrorHandler, useValue: errorHandler }] });
    registry = TestBed.inject(ScreenActionRegistry);
  });

  it('runs an action from its shortcut and claims the key from the browser', () => {
    const save = action('save', { shortcut: 'Ctrl+S' });
    registry.register([save]);
    const e = press('s', { ctrlKey: true });
    expect(save.run).toHaveBeenCalledTimes(1);
    expect(e.defaultPrevented).toBe(true);
  });

  it('an action may have several shortcuts (Ctrl+S and F10 both save)', async () => {
    const save = action('save', { shortcut: ['Ctrl+S', 'F10'] });
    registry.register([save]);
    press('s', { ctrlKey: true });
    await Promise.resolve(); // let the first run finish: a press while it is still running is ignored (no double save)
    await Promise.resolve();
    press('F10');
    expect(save.run).toHaveBeenCalledTimes(2);
  });

  it('a disabled action still swallows its shortcut (no browser "Save page") but does not run', async () => {
    const save = action('save', { shortcut: 'Ctrl+S', enabled: signal(false) });
    registry.register([save]);
    expect(press('s', { ctrlKey: true }).defaultPrevented).toBe(true);
    expect(save.run).not.toHaveBeenCalled();
    expect(await registry.run('save')).toEqual({ ok: false, reason: 'disabled' });
  });

  it('leaves unregistered keys alone', () => {
    registry.register([action('save', { shortcut: 'Ctrl+S' })]);
    expect(press('p', { ctrlKey: true }).defaultPrevented).toBe(false);
  });

  it('respects a component that already handled the key', () => {
    const lookup = action('lookup', { shortcut: 'F2' });
    registry.register([lookup]);
    const input = document.createElement('input');
    document.body.appendChild(input);
    input.addEventListener('keydown', (e) => e.preventDefault()); // e.g. field-level F2 lookup
    press('F2', { target: input });
    expect(lookup.run).not.toHaveBeenCalled();
    input.remove();
  });

  it('does not steal plain keys while typing, but Ctrl combos and F-keys still work', () => {
    const newRow = action('newRow', { shortcut: 'N' });
    const save = action('save', { shortcut: 'Ctrl+S' });
    const total = action('total', { shortcut: 'F9' });
    registry.register([newRow, save, total]);
    const input = document.createElement('input');
    document.body.appendChild(input);

    expect(press('n', { target: input }).defaultPrevented).toBe(false);
    press('s', { ctrlKey: true, target: input });
    press('F9', { target: input });

    expect(newRow.run).not.toHaveBeenCalled();
    expect(save.run).toHaveBeenCalledTimes(1);
    expect(total.run).toHaveBeenCalledTimes(1);
    press('n'); // focus on body: plain key is fine
    expect(newRow.run).toHaveBeenCalledTimes(1);
    input.remove();
  });

  it('ignores key-repeat so holding Ctrl+S saves once', () => {
    const save = action('save', { shortcut: 'Ctrl+S' });
    registry.register([save]);
    press('s', { ctrlKey: true });
    press('s', { ctrlKey: true, repeat: true });
    press('s', { ctrlKey: true, repeat: true });
    expect(save.run).toHaveBeenCalledTimes(1);
  });

  it('will not start an action again while its async run is pending (double-tap F9)', async () => {
    const gate = deferred();
    const post = action('post', { shortcut: 'F9', run: vi.fn(() => gate.promise) });
    registry.register([post]);

    const first = registry.run('post');
    expect(registry.isRunning('post')).toBe(true);
    press('F9');
    expect(await registry.run('post')).toEqual({ ok: false, reason: 'running' });
    expect(post.run).toHaveBeenCalledTimes(1);

    gate.resolve();
    expect(await first).toEqual({ ok: true });
    expect(registry.isRunning('post')).toBe(false);
  });

  it('clears the running flag when the action throws and reports keyboard errors to ErrorHandler', async () => {
    const boom = new Error('boom');
    const save = action('save', { shortcut: 'Ctrl+S', run: vi.fn(() => Promise.reject(boom)) });
    registry.register([save]);

    await expect(registry.run('save')).rejects.toBe(boom); // direct callers see the error
    expect(registry.isRunning('save')).toBe(false);

    press('s', { ctrlKey: true });
    await vi.waitFor(() => expect(errorHandler.handleError).toHaveBeenCalledWith(boom));
  });

  describe('scopes', () => {
    it('a modal scope hides the screen below it, and unregistering restores it', () => {
      const billSave = action('save', { shortcut: 'Ctrl+S' });
      const billPrint = action('print', { shortcut: 'Ctrl+P' });
      registry.register([billSave, billPrint]);
      const closeDialog = registry.register([action('pick', { shortcut: 'Enter' })], { modal: true });

      press('s', { ctrlKey: true });
      expect(billSave.run).not.toHaveBeenCalled();
      expect(registry.list().map((a) => a.id)).toEqual(['pick']);

      closeDialog();
      press('s', { ctrlKey: true });
      expect(billSave.run).toHaveBeenCalledTimes(1);
      expect(registry.list().map((a) => a.id)).toEqual(['save', 'print']);
    });

    it('a non-modal scope adds to the screen and wins clashes', () => {
      const screenDelete = action('delete', { shortcut: 'Ctrl+D' });
      registry.register([screenDelete, action('save', { shortcut: 'Ctrl+S' })]);
      const gridDelete = action('delete', { shortcut: 'Ctrl+D' });
      registry.register([gridDelete, action('addRow', { shortcut: 'Alt+N' })]);

      press('d', { ctrlKey: true });
      expect(gridDelete.run).toHaveBeenCalledTimes(1);
      expect(screenDelete.run).not.toHaveBeenCalled();
      expect(registry.list().map((a) => a.id)).toEqual(['delete', 'addRow', 'save']);
    });

    it('unregisters out of order by identity, and twice is harmless', () => {
      const a = registry.register([action('a')]);
      registry.register([action('b')]);
      a();
      a();
      expect(registry.list().map((x) => x.id)).toEqual(['b']);
    });

    it('rejects duplicate ids or shortcuts inside one registration', () => {
      expect(() => registry.register([action('x'), action('x')])).toThrow(/Duplicate action id/);
      expect(() => registry.register([action('x', { shortcut: 'ctrl+s' }), action('y', { shortcut: 'Ctrl+S' })])).toThrow(/used by both/);
    });
  });

  describe('AI surface', () => {
    it('list() is a JSON-safe snapshot that follows the enabled signal', () => {
      const enabled = signal(true);
      registry.register([action('save', { shortcut: 'Ctrl+S', enabled, allowAi: true })]);
      expect(registry.list()).toEqual([{ id: 'save', label: 'SAVE', shortcut: 'Ctrl+S', enabled: true, running: false, allowAi: true }]);
      enabled.set(false);
      expect(registry.list()[0].enabled).toBe(false);
      expect(() => JSON.stringify(registry.list())).not.toThrow();
    });

    it('AI may only run actions that opted in', async () => {
      const del = action('delete');
      const addRow = action('addRow', { allowAi: true });
      registry.register([del, addRow]);
      expect(await registry.run('delete', 'ai')).toEqual({ ok: false, reason: 'notAllowedForAi' });
      expect(await registry.run('addRow', 'ai')).toEqual({ ok: true });
      expect(await registry.run('delete', 'user')).toEqual({ ok: true });
      expect(await registry.run('nope')).toEqual({ ok: false, reason: 'unknownAction' });
      expect(del.run).toHaveBeenCalledTimes(1);
    });
  });

  describe('releaseFirst: a fresh press only (post, void, closing a count)', () => {
    afterEach(() => vi.useRealTimers());

    /** F9 opens a panel whose own F9 confirms, as on the billing counter. */
    function postLike() {
      const confirm = action('confirm', { shortcut: 'F9', releaseFirst: true });
      const ask = action('ask', { shortcut: 'F9', run: vi.fn(() => { registry.register([confirm], { modal: true }); }) });
      registry.register([ask]);
      return { ask, confirm };
    }

    it('a held key whose repeats carry no repeat flag never confirms; after letting go, the next press does', () => {
      const { ask, confirm } = postLike();
      press('F9');
      expect(ask.run).toHaveBeenCalledTimes(1);
      for (let i = 0; i < 5; i++) expect(press('F9').defaultPrevented).toBe(true); // still claimed from the browser
      expect(confirm.run).not.toHaveBeenCalled();
      release('F9');
      press('F9');
      expect(confirm.run).toHaveBeenCalledTimes(1);
    });

    it('the flagged repeat is ignored too', () => {
      const { confirm } = postLike();
      press('F9');
      press('F9', { repeat: true });
      expect(confirm.run).not.toHaveBeenCalled();
    });

    it('a first repeat after 1.1 s (Windows\' longest repeat delay is about 1 s) still counts as held', () => {
      vi.useFakeTimers();
      const { confirm } = postLike();
      press('F9');
      vi.advanceTimersByTime(1_100);
      press('F9');
      expect(confirm.run).not.toHaveBeenCalled();
    });

    it('a lost key-up never leaves the key dead: the mark lapses 2 s after the last key-down', () => {
      vi.useFakeTimers();
      const { confirm } = postLike();
      press('F9');
      vi.advanceTimersByTime(2_001);
      press('F9');
      expect(confirm.run).toHaveBeenCalledTimes(1);
    });

    it.each([
      ['the window loses the focus', () => window.dispatchEvent(new Event('blur'))],
      ['the tab is hidden', () => {
        Object.defineProperty(document, 'visibilityState', { value: 'hidden', configurable: true });
        document.dispatchEvent(new Event('visibilitychange'));
        Object.defineProperty(document, 'visibilityState', { value: 'visible', configurable: true });
      }],
    ])('a key-up lost because %s: the next press counts at once', (_, lose) => {
      const { confirm } = postLike();
      press('F9');
      lose();
      press('F9');
      expect(confirm.run).toHaveBeenCalledTimes(1);
    });

    it('a click or run(id) is a deliberate action of its own and is not held back', async () => {
      const { confirm } = postLike();
      press('F9');
      await registry.run('confirm');
      expect(confirm.run).toHaveBeenCalledTimes(1);
    });

    it('without the option a key-down without the repeat flag runs the action again, as before', async () => {
      const next = action('next', { shortcut: 'F8' });
      registry.register([next]);
      press('F8');
      await Promise.resolve(); // the first run has ended
      press('F8');
      expect(next.run).toHaveBeenCalledTimes(2);
    });

    it('another key held does not hold this one back', () => {
      const { confirm } = postLike();
      press('F9');
      release('F9');
      press('F8');
      press('F9');
      expect(confirm.run).toHaveBeenCalledTimes(1);
    });
  });

  it('removes its document listener when the injector is destroyed', () => {
    const save = action('save', { shortcut: 'Ctrl+S' });
    registry.register([save]);
    TestBed.resetTestingModule();
    press('s', { ctrlKey: true });
    expect(save.run).not.toHaveBeenCalled();
  });
});
