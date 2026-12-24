import { Browser, BrowserContext, expect, Locator, Page, test as base, TestInfo } from '@playwright/test';
import { env, staff } from './env';
import { parseInr, Dec } from './money';
import { field, focused, ScreenWatch } from './screen';

export type Who = 'owner' | 'cashier1' | 'cashier2' | 'manager';

/** One counter: a browser window (its own context: own cookies and storage, like another PC) signed in as one user. */
export class Desk {
  constructor(readonly context: BrowserContext, readonly page: Page, readonly watch: ScreenWatch, readonly who: Who,
    readonly login: string, public password: string) {}

  /** Prints never open a dialog in a test: window.print records what the print host holds instead. */
  static async open(browser: Browser, who: Who, info: TestInfo, signIn = true, as?: { login: string; password: string }): Promise<Desk> {
    const context = await browser.newContext({
      baseURL: env.baseUrl, ignoreHTTPSErrors: true, viewport: { width: 1366, height: 768 }, locale: 'en-IN', timezoneId: 'Asia/Kolkata',
    });
    await context.addInitScript(() => {
      // window.print() records what the print host holds and opens no dialog. The app's 1 s fallback timer that
      // follows it (BillPrintService) is held back, so the print page stays mounted until the test has looked at it
      // and sends 'afterprint' itself (as Chrome does when its dialog closes).
      const w = window as unknown as { __prints: { text: string }[]; print: () => void };
      w.__prints = [];
      let holdNextTimer = false;
      const realSetTimeout = window.setTimeout.bind(window);
      (window as any).setTimeout = (fn: TimerHandler, ms?: number, ...args: unknown[]) => {
        if (holdNextTimer && ms === 1000) {
          holdNextTimer = false;
          return 0;
        }
        return realSetTimeout(fn, ms, ...args);
      };
      w.print = () => {
        const host = document.querySelector('.cf-print-host') as HTMLElement | null;
        w.__prints.push({ text: host?.innerText ?? '' });
        holdNextTimer = true;
      };
    });
    const page = await context.newPage();
    const { login, password } = as ?? (who === 'owner' ? { login: env.ownerLogin, password: env.ownerPassword } : staff()[who]);
    const desk = new Desk(context, page, new ScreenWatch(page, who, info), who, login, password);
    if (signIn) await desk.signIn();
    return desk;
  }

  /** Sign-in by keyboard: the cursor starts in the login box. */
  async signIn() {
    const p = this.page;
    if (!p.url().startsWith(env.baseUrl)) await p.goto('/');
    const login = p.locator('[data-cf-field=loginName]');
    await expect(login).toBeVisible();
    // A remembered login puts the cursor in the password box instead.
    const remembered = (await login.inputValue()) === this.login;
    await this.watch.visit('sign-in', { focus: remembered ? p.locator('[data-cf-field=password]') : login });
    if (!remembered) {
      await p.keyboard.press('Control+a');
      await p.keyboard.type(this.login);
      await p.keyboard.press('Tab');
    }
    await p.keyboard.type(this.password);
    await p.keyboard.press('Enter');
    await expect(p.locator('[data-cf-field=loginName]')).toBeHidden();
  }

  /** Alt+M, the screen's name, Enter: the menu's type-to-search (keyboard only). */
  async go(screen: string, url: RegExp) {
    await this.page.keyboard.press('Alt+M');
    await expect(this.page.locator('[data-cf-field=menuSearch]')).toBeFocused();
    await this.page.keyboard.type(screen);
    await this.page.keyboard.press('Enter');
    await expect(this.page).toHaveURL(url);
  }

  key(k: string) {
    return this.page.keyboard.press(k);
  }

  type(text: string) {
    return this.page.keyboard.type(text);
  }

  /** Replaces what the focused input holds (existing values are not selected on focus). */
  async retype(text: string) {
    await this.page.keyboard.press('Control+a');
    await this.page.keyboard.type(text);
  }

  focused() {
    return focused(this.page);
  }

  async close() {
    await this.context.close();
  }

  prints(): Promise<{ text: string }[]> {
    return this.page.evaluate(() => (window as unknown as { __prints: { text: string }[] }).__prints);
  }
}

/** The billing counter of one desk. */
export class Counter {
  readonly scanBox: Locator;
  readonly net: Locator;
  readonly postButton: Locator;
  readonly prompt: Locator;
  readonly posted: Locator;
  readonly status: Locator;

  constructor(readonly desk: Desk) {
    const p = desk.page;
    this.scanBox = p.locator('[data-cf-field=scan]');
    this.net = p.locator('[data-cf-field=netPayable]');
    this.postButton = p.locator('[data-cf-action=post]');
    this.prompt = p.locator('[data-cf-part=confirmPost]');
    this.posted = p.locator('[data-cf-part=posted]');
    this.status = p.locator('[data-cf-field=status]');
  }

  get page() {
    return this.desk.page;
  }

  /** A blank bill with the cursor in the scan box. */
  async openNew() {
    await this.page.goto('/sales/bill/new');
    await expect(this.scanBox).toBeFocused();
  }

  lineRow(tagNo: string) {
    return this.page.locator('[data-cf-part=lines] tr', { hasText: tagNo });
  }

  /** Types a tag number + Enter (what a scanner sends) and waits for its priced line. */
  async scan(tagNo: string) {
    await expect(this.scanBox).toBeFocused();
    await this.desk.type(tagNo);
    await this.desk.key('Enter');
    await expect(this.lineRow(tagNo)).toBeVisible();
    await this.priced();
  }

  /** The totals panel shows an up-to-date price. */
  async priced() {
    await expect(this.page.locator('[data-cf-field=updating]')).toBeHidden();
    await expect(this.page.locator('.bill-rail--stale')).toHaveCount(0);
    await expect(this.net).toBeVisible();
  }

  async netPayable(): Promise<Dec> {
    await this.priced();
    return parseInr(await this.net.innerText());
  }

  /** Walk-in customer by keyboard: Alt+2 goes to the party box; Enter past it to name, phone, address, state. */
  async walkIn(name: string, phone: string, address: string) {
    const p = this.page;
    await this.desk.key('Alt+2');
    await expect(field(p, 'partyId')).toBeFocused();
    await this.desk.key('Enter');
    await expect(field(p, 'custName')).toBeFocused();
    await this.desk.type(name);
    await this.desk.key('Enter');
    await this.desk.type(phone);
    await this.desk.key('Enter');
    await this.desk.type(address);
    await this.desk.key('Enter');
    await expect(field(p, 'custStateCode')).toBeFocused();
  }

  /** F8: what is due goes on a cash payment; the cursor goes to "cash received". Returns the amount due. */
  async payCashByF8(received?: string) {
    const due = await this.netPayable();
    await this.desk.key('F8');
    const cash = field(this.page, 'cashReceived');
    await expect(cash).toBeFocused();
    await expect(this.page.locator('[data-cf-field=paid]')).toHaveText(await this.net.innerText().then((t) => t.replace('₹', '').trim()));
    if (received) {
      await this.desk.type(received);
      await this.desk.key('Enter');
      await expect(this.postButton).toBeFocused();
    }
    return due;
  }

  /** First F9: the confirm panel, with the cursor on it. */
  async askPost() {
    await this.desk.key('F9');
    await expect(this.prompt).toBeVisible();
    await expect(this.prompt).toBeFocused();
  }

  /** Second F9: posted. Returns the invoice number. */
  async confirmPost(): Promise<string> {
    await this.desk.key('F9');
    return this.waitPosted();
  }

  async waitPosted(): Promise<string> {
    await expect(this.posted).toBeVisible({ timeout: 30_000 });
    await expect(this.page.locator('[data-cf-field=postedStatus]')).toHaveText(/Posted/);
    await expect(this.posted).toBeFocused();
    const no = (await this.page.locator('[data-cf-field=invoiceNo]').innerText()).trim();
    expect(no).toMatch(/^MAIN\/\d{4}\/\d{6}$/);
    return no;
  }

  /**
   * A bill ready to post, by keyboard: blank bill, the tags scanned, F8 (what is due as cash), Enter past "cash
   * received", the cursor on Post. Returns net payable.
   */
  async ready(tagNos: string[]): Promise<Dec> {
    await this.openNew();
    for (const no of tagNos) await this.scan(no);
    const net = await this.netPayable();
    await this.desk.key('F8');
    await expect(field(this.page, 'cashReceived')).toBeFocused();
    await expect(this.page.locator('[data-cf-field=paid]')).toHaveText((await this.net.innerText()).replace('₹', '').trim());
    await this.desk.key('Enter');
    await expect(this.postButton).toBeFocused();
    return net;
  }

  /** Opens a stored bill by its address (a posted one shows the posted panel). */
  async openBill(id: number | string) {
    await this.page.goto(`/sales/bill/${id}`);
    await expect(this.posted.or(this.scanBox).first()).toBeVisible();
  }

  /** F4, reason, F4 again (after letting go): voided with the refunds the panel filled in from the payments. */
  async voidByKeys(reason: string) {
    const p = this.page;
    await this.desk.key('F4');
    const panel = p.locator('[data-cf-part=void]');
    await expect(panel).toBeVisible();
    await expect(field(panel, 'reason')).toBeFocused();
    await this.desk.type(reason);
    await this.desk.watch.visit('void panel', { focus: field(panel, 'reason') });
    await this.desk.key('F4');
    await this.waitVoided();
  }

  async waitVoided() {
    await expect(this.page.locator('[data-cf-field=postedStatus]')).toHaveText(/Void/, { timeout: 30_000 });
    await expect(this.page.locator('[data-cf-part=void]')).toBeHidden();
  }
}

// ---------------------------------------------------------------- the drawer strip (posted bills list)

export interface Strip { bills: number; net: Dec; voided: number; received: Record<string, Dec>; refunded: Record<string, Dec>; drawer: Record<string, Dec> }

/** Opens today's posted bills list: by the menu with `keys`, else as a typed address. Returns its sums strip. */
export async function openBillsList(desk: Desk, keys = false) {
  const p = desk.page;
  if (keys) await desk.go('Posted bills', /\/sales\/bills$/);
  else await p.goto('/sales/bills');
  const sums = p.locator('[data-cf-part=sums]');
  await expect(sums).toBeVisible();
  return sums;
}

/**
 * Opens today's posted bills list and reads its sums strip. Only for someone who may see the day's cash (`cash.view`:
 * owner, admin, manager, auditor): for anyone else the server leaves the cash and net payable out (D21), so a strip read
 * from there would compare without the cash. That is refused here; check it with expectCashHidden() instead.
 */
export async function readStrip(desk: Desk, keys = false): Promise<Strip> {
  const sums = await openBillsList(desk, keys);
  if (await sums.locator('[data-cf-field="sum.cashHidden"]').count()) {
    throw new Error(`${desk.who} may not see the day's cash (D21): read the strip as the owner or a manager`);
  }
  const num = async (f: string) => Number((await sums.locator(`[data-cf-field="${f}"] span`).last().innerText()).trim());
  const byMode = async (prefix: string) => {
    const out: Record<string, Dec> = {};
    for (const el of await sums.locator(`[data-cf-field^="${prefix}"]`).all()) {
      const name = (await el.getAttribute('data-cf-field'))!.slice(prefix.length);
      if (['bills', 'netPayable', 'voided', 'dates', 'refunded', 'drawer'].includes(name)) continue;
      out[name] = parseInr(await el.locator('span').last().innerText());
    }
    return out;
  };
  return {
    bills: await num('sum.bills'),
    net: parseInr(await sums.locator('[data-cf-field="sum.netPayable"] span').last().innerText()),
    voided: await num('sum.voided'),
    received: await byMode('sum.'),
    refunded: await byMode('refund.'),
    drawer: await byMode('drawer.'),
  };
}

/**
 * D21: someone without `cash.view` (a cashier) sees no cash figure of a day that is not closed: no CASH line received,
 * given back or in the drawer, and no net payable (it minus the other modes would be the cash). The note says why.
 */
export async function expectCashHidden(desk: Desk, keys = false) {
  const sums = await openBillsList(desk, keys);
  await expect(sums.locator('[data-cf-field="sum.cashHidden"]')).toBeVisible();
  await expect(sums.locator('[data-cf-field="sum.CASH"], [data-cf-field="refund.CASH"], [data-cf-field="drawer.CASH"]')).toHaveCount(0);
  const net = sums.locator('[data-cf-field="sum.netPayable"]');
  await expect(net).toContainText('Shown once the day is closed');
  await expect(net).not.toContainText('₹');
  await desk.watch.visit('bills list, cash hidden');
}

/** What a test did with money, to compare with the strip's change (task item 5). */
export class Ledger {
  bills = 0;
  net = 0n;
  voided = 0;
  received: Record<string, Dec> = {};
  refunded: Record<string, Dec> = {};

  sale(net: Dec, payments: Record<string, Dec>) {
    this.bills++;
    this.net += net;
    for (const [m, a] of Object.entries(payments)) this.received[m] = (this.received[m] ?? 0n) + a;
  }

  /** A void of a bill posted today: it is no sale any more; its money stays received and is also given back. */
  void(net: Dec, refunds: Record<string, Dec>) {
    this.bills--;
    this.net -= net;
    this.voided++;
    for (const [m, a] of Object.entries(refunds)) this.refunded[m] = (this.refunded[m] ?? 0n) + a;
  }
}

/** The strip after = the strip before + what the test did, mode by mode (received, given back, in the drawer). */
export function expectStrip(before: Strip, after: Strip, l: Ledger) {
  const modes = new Set([...Object.keys(before.received), ...Object.keys(after.received), ...Object.keys(l.received),
    ...Object.keys(before.refunded), ...Object.keys(after.refunded), ...Object.keys(l.refunded)]);
  const show = (s: Strip) => ({
    bills: s.bills, net: s.net.toString(), voided: s.voided,
    ...Object.fromEntries([...modes].flatMap((m) => [
      [`received.${m}`, (s.received[m] ?? 0n).toString()], [`refunded.${m}`, (s.refunded[m] ?? 0n).toString()],
      [`drawer.${m}`, (s.drawer[m] ?? (s.received[m] ?? 0n) - (s.refunded[m] ?? 0n)).toString()],
    ])),
  });
  const expected: Strip = {
    bills: before.bills + l.bills, net: before.net + l.net, voided: before.voided + l.voided,
    received: {}, refunded: {}, drawer: {},
  };
  for (const m of modes) {
    expected.received[m] = (before.received[m] ?? 0n) + (l.received[m] ?? 0n);
    expected.refunded[m] = (before.refunded[m] ?? 0n) + (l.refunded[m] ?? 0n);
    expected.drawer[m] = expected.received[m] - expected.refunded[m];
  }
  // The strip shows a drawer line only once something was given back that day; without one it equals "received".
  expect(show(after), 'drawer strip = before + what this test did').toEqual(show(expected));
}

// ---------------------------------------------------------------- the test fixture

type OpenDesk = (who: Who, signIn?: boolean, as?: { login: string; password: string }) => Promise<Desk>;

export const test = base.extend<{ desks: OpenDesk }>({
  desks: async ({ browser }, use, info) => {
    const opened: Desk[] = [];
    await use(async (who, signIn = true, as) => {
      const d = await Desk.open(browser, who, info, signIn, as);
      opened.push(d);
      return d;
    });
    try {
      for (const d of opened) d.watch.assertClean();
    } finally {
      for (const d of opened) await d.context.close().catch(() => undefined);
    }
  },
});

export { expect };

/**
 * A known app bug: the test states what SHOULD happen and is marked as an expected failure (test.fail). `reached` is
 * set just before the check that shows the bug, so the report can tell "failed at the bug" from "failed on the way".
 */
export function knownBug(what: string) {
  test.fail(true, `KNOWN BUG: ${what}`);
  return () => test.info().annotations.push({ type: 'reached', description: 'the check that shows the bug' });
}
