/** A scanner sends its keys 5 to 30 ms apart; nobody types a whole tag number that fast. */
export const SCANNER_GAP_MS = 40;

/**
 * Was the text in the scan box typed or scanned? A scanner is a keyboard to the browser, so only the speed tells. It is a
 * hint for the result ("typed"), never a reason to refuse: a slow Bluetooth scanner may look typed.
 *
 * `event.timeStamp` is when the key arrived at the browser, not when our code ran: a busy page does not make it slower.
 */
export class KeyTiming {
  private keys = 0;
  private first = 0;
  private last = 0;
  private byHand = false;

  key(e: Pick<KeyboardEvent, 'key' | 'timeStamp' | 'repeat' | 'ctrlKey' | 'metaKey' | 'altKey'>): void {
    // A key held down repeats at scanner speed; correcting is something only a person does.
    if (e.repeat || e.key === 'Backspace' || e.key === 'Delete') this.byHand = true;
    if (e.key.length !== 1 || e.ctrlKey || e.metaKey || e.altKey) return;
    if (this.keys++ === 0) this.first = e.timeStamp;
    this.last = e.timeStamp;
  }

  /** The answer for a text of this length, and ready for the next one. Text without its keys was pasted or dropped in. */
  take(length: number): boolean {
    const typed = this.byHand || this.keys < 3 || this.keys < length || (this.last - this.first) / (this.keys - 1) > SCANNER_GAP_MS;
    this.keys = 0;
    this.byHand = false;
    return typed;
  }
}
