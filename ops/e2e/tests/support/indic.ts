import { CDPSession, Page } from '@playwright/test';

/**
 * A Hindi (InScript) or Gujarati keyboard, as Chrome sees it: each key press carries the physical key (`code`: KeyK,
 * Digit1) and the character the layout makes (`key`: क, ક, १). Playwright's own keyboard only sends US characters, so
 * the presses go through the DevTools protocol (Input.dispatchKeyEvent), which lets `key`, `code` and `text` differ,
 * like a real layout without an input method (IME). They are trusted events, as from a real keyboard.
 *
 * Not covered: an IME that composes characters (isComposing); a scanner on such a PC types through the same layout.
 */
type Layout = 'hi' | 'gu';

// The letter each key makes in the InScript layouts (unshifted). Close enough: what matters is that it is not Latin.
const LETTERS: Record<Layout, string> = {
  hi: 'ोवमेुिहपगरकतसलदजौीबनउएैटचय', // A..Z
  gu: 'ોવમેુિહપગરકતસલદજૌીબનઉએૈટચય',
};
const DIGITS: Record<Layout, string> = { hi: '०१२३४५६७८९', gu: '૦૧૨૩૪૫૬૭૮૯' };

const VK = (c: string) => c.toUpperCase().charCodeAt(0); // Windows virtual key = the US letter or digit

export class IndicKeyboard {
  private constructor(private readonly cdp: CDPSession, readonly layout: Layout) {}

  static async on(page: Page, layout: Layout): Promise<IndicKeyboard> {
    return new IndicKeyboard(await page.context().newCDPSession(page), layout);
  }

  /** What the layout makes for a US character on the same key (letters and digits; anything else unchanged). */
  charFor(c: string): { key: string; code: string } {
    const up = c.toUpperCase();
    if (up >= 'A' && up <= 'Z') return { key: LETTERS[this.layout][up.charCodeAt(0) - 65], code: `Key${up}` };
    if (c >= '0' && c <= '9') return { key: DIGITS[this.layout][Number(c)], code: `Digit${c}` };
    return { key: c, code: '' };
  }

  /** Types `latin` key by key with this layout (what the cashier's fingers, or a scanner, would press). */
  async type(latin: string) {
    for (const c of latin) {
      const { key, code } = this.charFor(c);
      const vk = VK(c);
      // A capital letter is Shift + the key, as a scanner sends it (the layout's shifted character; ours is close enough).
      const modifiers = c >= 'A' && c <= 'Z' ? 8 : 0;
      if (modifiers) await this.cdp.send('Input.dispatchKeyEvent', { type: 'rawKeyDown', key: 'Shift', code: 'ShiftLeft', windowsVirtualKeyCode: 16, modifiers });
      await this.cdp.send('Input.dispatchKeyEvent', { type: 'keyDown', key, code, text: key, unmodifiedText: key, windowsVirtualKeyCode: vk, modifiers });
      await this.cdp.send('Input.dispatchKeyEvent', { type: 'keyUp', key, code, windowsVirtualKeyCode: vk, modifiers });
      if (modifiers) await this.cdp.send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Shift', code: 'ShiftLeft', windowsVirtualKeyCode: 16 });
    }
  }

  /** Alt + a letter or digit key with this layout: the event's `key` is not Latin, its `code` is. */
  async alt(latin: string) {
    const { key, code } = this.charFor(latin);
    const vk = VK(latin);
    await this.cdp.send('Input.dispatchKeyEvent', { type: 'rawKeyDown', key: 'Alt', code: 'AltLeft', windowsVirtualKeyCode: 18, modifiers: 1 });
    await this.cdp.send('Input.dispatchKeyEvent', { type: 'rawKeyDown', key, code, windowsVirtualKeyCode: vk, modifiers: 1 });
    await this.cdp.send('Input.dispatchKeyEvent', { type: 'keyUp', key, code, windowsVirtualKeyCode: vk, modifiers: 1 });
    await this.cdp.send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Alt', code: 'AltLeft', windowsVirtualKeyCode: 18 });
  }

  async enter() {
    await this.cdp.send('Input.dispatchKeyEvent', { type: 'keyDown', key: 'Enter', code: 'Enter', text: '\r', windowsVirtualKeyCode: 13 });
    await this.cdp.send('Input.dispatchKeyEvent', { type: 'keyUp', key: 'Enter', code: 'Enter', windowsVirtualKeyCode: 13 });
  }
}
