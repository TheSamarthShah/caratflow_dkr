/** Files the browser makes itself: nothing leaves the PC. */

/**
 * One CSV cell. Always in quotes, so commas and line breaks stay inside. Excel runs a cell that starts with = + - or @ as a
 * formula, also from a CSV; text that came from a file nobody checked must never do that, so it gets a ' in front.
 */
export function csvCell(value: string | number | null | undefined): string {
  const text = String(value ?? '');
  const safe = typeof value === 'string' && /^[=+\-@\t\r\n]/.test(text) ? `'${text}` : text;
  return `"${safe.replaceAll('"', '""')}"`;
}

/** Offers `text` as a download. The BOM in front tells Excel that it is UTF-8 (Gujarati, Hindi). */
export function downloadCsv(name: string, text: string, document: Document): void {
  const url = URL.createObjectURL(new Blob(['\uFEFF', text], { type: 'text/csv;charset=utf-8' }));
  const link = document.createElement('a');
  link.href = url;
  link.download = name;
  link.click();
  // Not at once: some browsers read the blob only after the click has returned.
  setTimeout(() => URL.revokeObjectURL(url), 10_000);
}
