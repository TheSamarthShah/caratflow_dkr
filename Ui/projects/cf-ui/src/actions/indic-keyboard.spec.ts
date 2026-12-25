import { describe, expect, it } from 'vitest';
import { shortcutFromEvent } from './screen-action';

/**
 * A Hindi (InScript) or Gujarati keyboard switched on in Windows changes event.key (the character) but not event.code
 * (the physical key). Shortcuts are read from event.code, so they work the same in every keyboard language.
 */
describe('shortcuts with a Hindi or Gujarati keyboard', () => {
  const press = (key: string, code: string, init: KeyboardEventInit = {}) =>
    shortcutFromEvent(new KeyboardEvent('keydown', { key, code, ...init }));

  it('Alt+letter is the physical key, whatever character the layout gives', () => {
    expect(press('ौ', 'KeyQ', { altKey: true })).toBe('alt+q'); // Hindi InScript Q
    expect(press('ૌ', 'KeyQ', { altKey: true })).toBe('alt+q'); // Gujarati InScript Q
    expect(press('म', 'KeyC', { altKey: true })).toBe('alt+c');
    expect(press('ો', 'KeyH', { altKey: true })).toBe('alt+h');
  });

  it('Ctrl+letter and Alt+digit too', () => {
    expect(press('े', 'KeyS', { ctrlKey: true })).toBe('ctrl+s');
    expect(press('१', 'Digit1', { altKey: true })).toBe('alt+1');
    expect(press('૧', 'Digit1', { altKey: true })).toBe('alt+1');
  });

  it('function keys and Enter are the same in every layout', () => {
    expect(press('F9', 'F9')).toBe('f9');
    expect(press('Enter', 'Enter')).toBe('enter');
  });
});
