import { signal } from '@angular/core';
import { describe, expect, it } from 'vitest';
import { keyHints } from './key-hints';
import { ScreenAction } from './screen-action';

const action = (id: string, shortcut?: string | string[], enabled = true): ScreenAction => ({
  id, label: id.toUpperCase(), shortcut, enabled: signal(enabled), run: () => undefined,
});

describe('keyHints', () => {
  const actions = [action('save', ['F10', 'Ctrl+S']), action('print'), action('addRow', 'Ctrl+Ins'), action('hold', 'F8', false)];

  it('lists enabled actions that have a shortcut, first shortcut only, in registration order', () => {
    expect(keyHints(actions)).toEqual([
      { key: 'F10', label: 'SAVE' },
      { key: 'Ctrl+Ins', label: 'ADDROW' },
    ]);
  });

  it('follows the given ids (order and selection) and skips unknown ones', () => {
    expect(keyHints(actions, ['addRow', 'missing', 'save'])).toEqual([
      { key: 'Ctrl+Ins', label: 'ADDROW' },
      { key: 'F10', label: 'SAVE' },
    ]);
  });
});
