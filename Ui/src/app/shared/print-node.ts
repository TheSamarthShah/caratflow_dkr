/**
 * Prints one element of the page and nothing else. The app frame (100dvh, overflow hidden) would cut it after one page, so a
 * COPY of it goes directly under <body> while the dialog is open; `body.cf-printing` hides the rest (styles.scss).
 * cloneNode keeps the attributes Angular puts on elements for component styles, so the copy looks the same.
 * Resolves when the dialog has closed and the copy is gone. The cursor stays where it was: hiding the page can take it away.
 */
export async function printNode(node: HTMLElement): Promise<void> {
  const doc = node.ownerDocument;
  const view = doc.defaultView!;
  const cursor = doc.activeElement as HTMLElement | null;
  const text = cursor instanceof HTMLInputElement || cursor instanceof HTMLTextAreaElement ? cursor : null;
  const [from, to] = [text?.selectionStart ?? null, text?.selectionEnd ?? null];
  const host = doc.createElement('div');
  host.className = 'cf-print-host';
  host.appendChild(node.cloneNode(true));
  doc.body.appendChild(host);
  doc.body.classList.add('cf-printing');
  await new Promise<void>((resolve) => {
    let done = false;
    const finish = () => {
      if (done) return;
      done = true;
      view.removeEventListener('afterprint', finish);
      doc.body.classList.remove('cf-printing');
      host.remove();
      if (cursor?.isConnected && doc.activeElement === doc.body) {
        cursor.focus({ preventScroll: true });
        // A number field selects its text on focus: without this, "3.2", print, "5" would become 5 and not 3.25.
        if (from !== null) text!.setSelectionRange(from, to);
      }
      resolve();
    };
    view.addEventListener('afterprint', finish);
    view.print(); // Chrome waits here until the dialog closes; a browser that does not fires afterprint later
    view.setTimeout(finish, 1000);
  });
}
