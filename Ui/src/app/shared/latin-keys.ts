/**
 * Tag numbers, HUIDs and barcodes are Latin letters and digits only. A barcode scanner types like a keyboard, so with
 * a Hindi or Gujarati keyboard switched on in Windows (InScript), "RG00012" arrives as Devanagari or Gujarati letters
 * and no tag is found. event.code is the physical key whatever the layout: for a letter or digit key that gave a
 * non-Latin character, the scan boxes put the key's Latin character (US layout) in its place.
 *
 * Left alone: plain Latin keys, Ctrl/Alt shortcuts, and an IME that composes (event.isComposing, key "Process": phonetic
 * input tools); such an IME still turns a scan into its script (see the languages report).
 */
const US_PUNCTUATION: Record<string, readonly [string, string]> = {
  Minus: ['-', '_'], Equal: ['=', '+'], Slash: ['/', '?'], Period: ['.', '>'], Comma: [',', '<'],
  Semicolon: [';', ':'], Quote: ["'", '"'], BracketLeft: ['[', '{'], BracketRight: [']', '}'], Backslash: ['\\', '|'], Backquote: ['`', '~'],
};

/** The Latin character for this key press, or null when the browser's own character is already right (or not ours). */
export function latinForKey(e: KeyboardEvent): string | null {
  if (e.isComposing || e.ctrlKey || e.altKey || e.metaKey || e.key.length !== 1 || /^[\x20-\x7e]$/.test(e.key)) return null;
  if (/^Key[A-Z]$/.test(e.code)) return e.shiftKey ? e.code.slice(3) : e.code.slice(3).toLowerCase();
  if (/^Digit\d$/.test(e.code) && !e.shiftKey) return e.code.slice(5);
  if (/^Numpad\d$/.test(e.code)) return e.code.slice(6);
  return US_PUNCTUATION[e.code]?.[e.shiftKey ? 1 : 0] ?? null;
}

/** Types the Latin character into the box instead of the layout's one. True when it did (the key press is then used up). */
export function typeLatin(e: KeyboardEvent, box: HTMLInputElement): boolean {
  const char = latinForKey(e);
  if (char === null) return false;
  e.preventDefault();
  box.setRangeText(char, box.selectionStart ?? box.value.length, box.selectionEnd ?? box.value.length, 'end');
  box.dispatchEvent(new Event('input', { bubbles: true })); // the screen's (input) handler sees it like a typed key
  return true;
}
