import { expect, Locator, Page, TestInfo } from '@playwright/test';
import { mkdirSync } from 'node:fs';
import { join } from 'node:path';

/**
 * What every screen visit is checked for (task item 6):
 *  - no error in the browser console and no uncaught exception (collected all along, asserted at the end of the test);
 *  - no missing text key shown to the user: MessageService shows an unknown code as the code itself (e.g. HUID_MISSING),
 *    so visible text of the form WORD_WORD is a key without its text;
 *  - the cursor is where the cashier needs it (each visit names the element that must have the focus);
 *  - a screenshot of each screen, numbered in visit order, under test-results/screens/<test>/.
 */
export class ScreenWatch {
  readonly consoleErrors: string[] = [];
  readonly pageErrors: string[] = [];
  /** Network failures the test caused on purpose (an aborted answer): Chrome logs them as console errors. */
  private readonly expectedNetwork: RegExp[] = [];
  private shots = 0;
  private readonly dir: string;

  constructor(readonly page: Page, readonly who: string, private readonly info: TestInfo) {
    this.dir = join(__dirname, '..', '..', 'test-results', 'screens', safe(info.titlePath.slice(1).join(' - ')));
    mkdirSync(this.dir, { recursive: true });
    page.on('console', (m) => {
      if (m.type() === 'error') this.consoleErrors.push(`${m.text()} @ ${m.location().url}`);
    });
    page.on('pageerror', (e) => this.pageErrors.push(`${e.name}: ${e.message}`));
  }

  /**
   * Chrome writes "Failed to load resource: ... 409 (Conflict)" for every refused request: that is the browser's own
   * network log, not an app error. Such a line counts only if its status is not one the test expected.
   */
  expectNetworkFailure(pattern: RegExp) {
    this.expectedNetwork.push(pattern);
  }

  /** A visit: screenshot, no raw text key on the screen, focus on `focus` (if given). */
  async visit(name: string, opts: { focus?: Locator | null; allowKeys?: RegExp } = {}) {
    if (opts.focus) await expect(opts.focus, `${this.who} · ${name}: the cursor`).toBeFocused();
    await this.noRawKeys(name, opts.allowKeys);
    this.shots++;
    const file = join(this.dir, `${String(this.shots).padStart(2, '0')}-${this.who}-${safe(name)}.png`);
    await this.page.screenshot({ path: file, fullPage: false });
    await this.info.attach(`${this.who} · ${name}`, { path: file, contentType: 'image/png' });
  }

  async noRawKeys(where: string, allow?: RegExp) {
    // Visible text, plus the values of fields the user can't type into (a read-only input shows a stored code as-is).
    const text = [await this.page.locator('body').innerText(), ...(await this.page.locator('input[readonly], input:disabled').evaluateAll(
      (els) => els.filter((e) => (e as HTMLElement).offsetParent !== null).map((e) => (e as HTMLInputElement).value)))].join('\n');
    const keys = [...new Set(text.match(/\b[A-Z][A-Z0-9]+(?:_[A-Z0-9]+)+\b/g) ?? [])].filter((k) => !allow?.test(k));
    expect(keys, `${this.who} · ${where}: text keys shown without their text`).toEqual([]);
  }

  /** Called at the end of each test. */
  assertClean() {
    const status = /status of (\d{3})/;
    const unexpected = this.consoleErrors.filter((line) => {
      if (this.expectedNetwork.some((p) => p.test(line))) return false;
      const m = status.exec(line);
      // A refusal the app shows itself (4xx) is the browser's network log; a 5xx is always reported.
      return !(m && Number(m[1]) >= 400 && Number(m[1]) < 500 && line.startsWith('Failed to load resource'));
    });
    expect(unexpected, `${this.who}: errors in the browser console`).toEqual([]);
    expect(this.pageErrors, `${this.who}: uncaught exceptions in the page`).toEqual([]);
  }
}

const safe = (s: string) => s.replace(/[^a-zA-Z0-9._-]+/g, '-').replace(/-+/g, '-').slice(0, 90);

/** The element that has the focus, for messages. */
export async function focused(page: Page): Promise<string> {
  return page.evaluate(() => {
    const a = document.activeElement;
    if (!a || a === document.body) return 'BODY';
    return a.getAttribute('data-cf-field') ?? a.closest('[data-cf-field]')?.getAttribute('data-cf-field') ?? a.getAttribute('data-cf-action') ?? a.tagName;
  });
}

/** The cf-form editor of a field (cf-form ids are `cf-form-N-<field>-input`). */
export const field = (scope: Page | Locator, name: string) => scope.locator(`[id$="-${name}-input"]`).first();
