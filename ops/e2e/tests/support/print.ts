import { expect } from '@playwright/test';
import { Desk } from './fixtures';

/**
 * Ctrl+P on a posted bill. The app renders the tax invoice into `.cf-print-host` and calls window.print(), which the
 * test replaced (no dialog, see Desk.open). While the app's print page is still mounted, it is screenshotted with print
 * media, as the browser would print it; then 'afterprint' lets the app take it away itself. Returns the page's text.
 */
export async function printByKeys(desk: Desk, shot: string): Promise<string> {
  const p = desk.page;
  const before = (await desk.prints()).length;
  await desk.key('Control+p');
  await expect.poll(async () => (await desk.prints()).length, { message: 'window.print() was called' }).toBe(before + 1);
  const { text } = (await desk.prints())[before];
  await p.emulateMedia({ media: 'print' });
  await desk.watch.visit(shot);
  await p.emulateMedia({ media: 'screen' });
  await p.evaluate(() => window.dispatchEvent(new Event('afterprint')));
  await expect(p.locator('.cf-print-host')).toHaveCount(0);
  await expect(p.locator('body.cf-printing')).toHaveCount(0);
  return text;
}
