import { describe, expect, it } from 'vitest';
import { latinForKey, typeLatin } from './latin-keys';

const key = (key: string, code: string, init: KeyboardEventInit = {}) => new KeyboardEvent('keydown', { key, code, cancelable: true, ...init });

describe('scan boxes with a Hindi or Gujarati keyboard', () => {
  it('a letter or digit key that gave Devanagari or Gujarati becomes its Latin character', () => {
    expect(latinForKey(key('ी', 'KeyR', { shiftKey: true }))).toBe('R'); // Hindi InScript
    expect(latinForKey(key('ુ', 'KeyG', { shiftKey: true }))).toBe('G'); // Gujarati InScript
    expect(latinForKey(key('ि', 'KeyF'))).toBe('f');
    expect(latinForKey(key('१', 'Digit1'))).toBe('1');
    expect(latinForKey(key('૦', 'Numpad0'))).toBe('0');
    expect(latinForKey(key('ृ', 'Minus'))).toBe('-');
  });

  it('a Latin character, a shortcut and an IME composing are left alone', () => {
    expect(latinForKey(key('R', 'KeyR', { shiftKey: true }))).toBeNull();
    expect(latinForKey(key('ौ', 'KeyQ', { altKey: true }))).toBeNull();
    expect(latinForKey(key('Process', 'KeyR'))).toBeNull();
    expect(latinForKey(key('र', 'KeyR', { isComposing: true }))).toBeNull();
    expect(latinForKey(key('Enter', 'Enter'))).toBeNull();
  });

  it('a whole scan of RG00012 typed in Hindi InScript lands in the box as RG00012', () => {
    const box = document.createElement('input');
    let inputs = 0;
    box.addEventListener('input', () => inputs++);
    const presses: [string, string, boolean][] = [['ी', 'KeyR', true], ['ु', 'KeyG', true], ['0', 'Digit0', false], ['0', 'Digit0', false],
      ['०', 'Digit0', false], ['१', 'Digit1', false], ['२', 'Digit2', false]];
    for (const [k, code, shiftKey] of presses) {
      const e = key(k, code, { shiftKey });
      if (!typeLatin(e, box)) box.value += k; // what the browser would type itself
    }
    expect(box.value).toBe('RG00012');
    expect(inputs).toBe(5);
  });
});
