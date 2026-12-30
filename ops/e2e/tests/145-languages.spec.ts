import { Page } from '@playwright/test';
import { Counter, Desk, expect, test } from './support/fixtures';
import { IndicKeyboard } from './support/indic';
import { inLanguage, Lang, switchTo } from './support/language';
import { field } from './support/screen';
import { billIdOf, prepare } from './support/setup';

/**
 * Hindi and Gujarati in the browser (D9).
 *
 * 1. A cashier picks Gujarati on the sign-in page and signs in; scans with a Gujarati keyboard (the tag number still
 *    goes in as Latin letters and digits), posts a bill; starts the next bill, switches to Hindi in the top bar in the
 *    middle of it (the half-made bill stays: same line, same amount), scans the second piece with a Hindi keyboard,
 *    uses Alt+1 / Alt+M with that keyboard, posts. The owner, signed in in Hindi, voids the first bill.
 *    The day is closed by spec 15 (the owner works in Hindi there): there is one closing per branch and day, and spec
 *    15 must run last, so this file is named to sort before it.
 * 2. Every main screen in English, Hindi and Gujarati at 1366x768: a screenshot of each, and no text that is cut off or
 *    spills out of its box in Hindi or Gujarati unless it does so in English too.
 * 3. A test language: every text of the dictionary in ⟦ ⟧ brackets. Whatever shows on a screen without brackets did
 *    not come from the texts (hard-coded English). Data the test typed or the shop's own names are left out.
 */

/** The sign-in page: pick a language with its button, then sign in. */
async function signInIn(d: Desk, lang: Lang) {
  await d.page.goto('/');
  await d.page.locator(`[data-cf-action="language:${lang}"]`).click();
  await inLanguage(d.page, lang);
  await expect(d.page.locator(`[data-cf-action="language:${lang}"]`)).toHaveAttribute('aria-pressed', 'true');
  await d.page.locator('[data-cf-field=loginName]').focus(); // the click took the cursor to the button
  await d.signIn();
  await inLanguage(d.page, lang); // still after sign-in: remembered in this browser
}

/** Posted, without reading the status word (it is in the screen's language). */
async function posted(c: Counter) {
  await expect(c.posted).toBeVisible({ timeout: 30_000 });
  await expect(c.page.locator('[data-cf-field=invoiceNo]')).toHaveText(/^MAIN\/\d{4}\/\d{6}$/);
}

const SCRIPT: Record<Lang, RegExp> = { en: /[A-Za-z]/, hi: /[\u0900-\u097F]/, gu: /[\u0A80-\u0AFF]/ };

test('Gujarati sign-in and bill; Hindi in the middle of the next bill; the owner voids in Hindi', async ({ desks }) => {
  const [first, second, third] = await prepare('7700', ['1.051', '1.062', '1.073']);
  const k = await desks('cashier1', false);
  await signInIn(k, 'gu');
  await expect(k.page.locator('body')).toContainText(SCRIPT.gu);
  await k.watch.visit('home in Gujarati');

  // A bill in Gujarati, the piece scanned with a Gujarati keyboard.
  const c = new Counter(k);
  await c.openNew();
  const guKeys = await IndicKeyboard.on(k.page, 'gu');
  await guKeys.type(first.tagNo);
  await expect(c.scanBox, 'the scan box holds Latin text typed with a Gujarati keyboard').toHaveValue(first.tagNo);
  await guKeys.enter();
  await expect(c.lineRow(first.tagNo)).toBeVisible();
  await c.priced();
  await expect(c.postButton).toContainText('પાકું કરો');
  await k.key('F8');
  await expect(field(k.page, 'cashReceived')).toBeFocused();
  await k.key('Enter');
  await expect(c.postButton).toBeFocused();
  await k.watch.visit('bill in Gujarati', { focus: c.postButton });
  await c.askPost();
  await k.watch.visit('confirm post in Gujarati');
  await k.key('F9');
  await posted(c);
  const voidId = billIdOf(k.page);

  // The next bill: one piece in Gujarati, then Hindi from the top bar. The half-made bill stays as it was.
  await c.openNew();
  await guKeys.type(second.tagNo);
  await guKeys.enter();
  await expect(c.lineRow(second.tagNo)).toBeVisible();
  const netBefore = await c.netPayable();
  const url = k.page.url();
  await switchTo(k, 'hi');
  expect(k.page.url(), 'no reload, no new page').toBe(url);
  await expect(c.lineRow(second.tagNo)).toBeVisible();
  expect(await c.netPayable(), 'the amount does not change with the language').toBe(netBefore);
  await expect(c.postButton).toContainText('पक्का करें');

  // Shortcuts with a Hindi keyboard: Alt+1 back to the scan box (the language box had the cursor), the scan in Latin.
  const hiKeys = await IndicKeyboard.on(k.page, 'hi');
  await hiKeys.alt('1');
  await expect(c.scanBox, 'Alt+1 with a Hindi keyboard').toBeFocused();
  await hiKeys.type(third.tagNo);
  await expect(c.scanBox, 'the scan box holds Latin text typed with a Hindi keyboard').toHaveValue(third.tagNo);
  await hiKeys.enter();
  await expect(c.lineRow(third.tagNo)).toBeVisible();
  await c.priced();
  await k.key('F8');
  await expect(field(k.page, 'cashReceived')).toBeFocused();
  await k.key('Enter');
  await k.watch.visit('bill in Hindi, two pieces', { focus: c.postButton });
  await c.askPost();
  await k.key('F9');
  await posted(c);
  await k.watch.visit('posted in Hindi', { focus: c.posted });

  // Alt+M with a Hindi keyboard opens the menu search; Hindi or English names both find the screen.
  await hiKeys.alt('m');
  await expect(k.page.locator('[data-cf-field=menuSearch]'), 'Alt+M with a Hindi keyboard').toBeFocused();
  await k.type('Posted bills');
  await k.key('Enter');
  await expect(k.page).toHaveURL(/\/sales\/bills$/);
  await k.watch.visit('posted bills in Hindi');

  // The owner, in Hindi from the sign-in page, voids the first bill.
  const owner = await desks('owner', false);
  await signInIn(owner, 'hi');
  const oc = new Counter(owner);
  await oc.openBill(voidId);
  await owner.key('F4');
  const panel = owner.page.locator('[data-cf-part=void]');
  await expect(field(panel, 'reason')).toBeFocused();
  await owner.type('Customer changed her mind');
  await owner.watch.visit('void panel in Hindi', { focus: field(panel, 'reason') });
  await owner.key('F4');
  await expect(owner.page.locator('.bill-posted__label--void')).toBeVisible({ timeout: 30_000 });
  await expect(panel).toBeHidden();
  await owner.watch.visit('voided in Hindi');
});

/** The main screens of the menu (the stock count scan screen is left out: it would start the branch's count). */
const SCREENS: { name: string; url: string; storedCodes?: boolean }[] = [
  { name: 'home', url: '/' },
  { name: 'bill', url: '/sales/bill/new' },
  { name: 'posted bills', url: '/sales/bills' },
  { name: 'estimates', url: '/sales/estimates' },
  { name: 'close the day', url: '/cash/close' },
  { name: 'cash in and out', url: '/cash/entries' },
  { name: 'cash days', url: '/cash/days' },
  { name: 'stock', url: '/stock' },
  { name: 'new tag', url: '/stock/tag/new' },
  { name: 'stock counts', url: '/stock/counts' },
  { name: 'weigh old gold', url: '/old-gold/weigh' },
  { name: 'old gold book', url: '/old-gold' },
  { name: 'new purchase bill', url: '/purchases/new' },
  { name: 'purchase bills', url: '/purchases' },
  { name: "supplier's account", url: '/purchases/accounts' },
  { name: 'pay a supplier', url: '/purchases/pay' },
  { name: 'due to suppliers', url: '/purchases/due' },
  { name: 'payments to suppliers', url: '/purchases/payments' },
  { name: 'return goods', url: '/purchases/return' },
  { name: 'returns to suppliers', url: '/purchases/returns' },
  { name: 'money back', url: '/purchases/money-back' },
  { name: 'send old gold out', url: '/old-gold/send' },
  { name: 'old gold sent out', url: '/old-gold/batches' },
  { name: 'rate history', url: '/s/rate-history' },
  // Shows the stored values of changed rows as they are (IN_STOCK): data, not a missing text.
  { name: 'change history', url: '/s/change-history', storedCodes: true },
  { name: 'parties', url: '/s/party' },
  { name: 'rates', url: '/s/rate' },
  { name: 'purities', url: '/s/purity' },
  { name: 'categories', url: '/s/item-category' },
  { name: 'stone types', url: '/s/stone-type' },
  { name: 'users', url: '/s/user' },
  { name: 'branches', url: '/s/branch' },
  { name: 'password', url: '/account/password' },
];

/** Waits until a screen has loaded: its route's chunk, its data, no loading bar. */
async function settle(page: Page) {
  await page.waitForLoadState('networkidle');
  await expect(page.locator('.cf-loading, mat-progress-bar')).toHaveCount(0);
}

/**
 * Text that does not fit its box: an element with text of its own whose content is wider or taller than the box
 * (cut off, or spilling over its neighbour). Text shortened on purpose (text-overflow: ellipsis, with a tooltip) is
 * left out. Returns one line per element: tag.class[data-cf-*]#n, n counting the same description.
 */
function overflowing(page: Page): Promise<string[]> {
  return page.evaluate(() => {
    const seen = new Map<string, number>();
    const out: string[] = [];
    for (const el of Array.from(document.body.querySelectorAll<HTMLElement>('*'))) {
      if (!el.offsetParent || el.closest('mat-icon, svg, .cf-print-host, [aria-hidden=true]')) continue;
      const own = Array.from(el.childNodes).some((n) => n.nodeType === Node.TEXT_NODE && n.textContent!.trim());
      if (!own) continue;
      const desc = `${el.tagName.toLowerCase()}.${Array.from(el.classList).filter((c) => !c.includes('ng-')).slice(0, 2).join('.')}`
        + `${el.dataset['cfField'] ? `[${el.dataset['cfField']}]` : ''}${el.dataset['cfAction'] ? `[${el.dataset['cfAction']}]` : ''}`;
      const n = (seen.get(desc) ?? 0) + 1;
      seen.set(desc, n);
      const s = getComputedStyle(el);
      if (s.textOverflow === 'ellipsis' || s.display === 'inline') continue;
      const wide = el.scrollWidth > el.clientWidth + 1 && el.clientWidth > 0;
      const tall = el.scrollHeight > el.clientHeight + 1 && el.clientHeight > 0 && s.overflowY !== 'auto' && s.overflowY !== 'scroll';
      if (wide || tall) out.push(`${desc}#${n}${wide ? ' wide' : ''}${tall ? ' tall' : ''}`);
    }
    if (document.documentElement.scrollWidth > window.innerWidth) out.push('page: scrolls sideways');
    return out;
  });
}

test('every main screen in English, Hindi and Gujarati: screenshots, nothing cut off that English shows whole', async ({ desks }) => {
  test.setTimeout(300_000);
  const owner = await desks('owner');
  const english = new Map<string, Set<string>>();
  const found: string[] = [];
  for (const lang of ['en', 'hi', 'gu'] as const) {
    await switchTo(owner, lang);
    for (const s of SCREENS) {
      await owner.page.goto(s.url);
      await settle(owner.page);
      await inLanguage(owner.page, lang);
      const issues = await overflowing(owner.page);
      if (lang === 'en') english.set(s.name, new Set(issues));
      else for (const i of issues) if (!english.get(s.name)!.has(i)) found.push(`${lang} · ${s.name}: ${i}`);
      await owner.watch.visit(`${lang} ${s.name}`, s.storedCodes ? { allowKeys: /./ } : {});
    }
  }
  await switchTo(owner, 'en'); // the owner's browser is used by later specs' sign-ins only through its own context
  await test.info().attach('cut off in hi/gu only', { body: found.join('\n') || '(none)', contentType: 'text/plain' });
  expect(found, 'text cut off or spilling in Hindi or Gujarati only').toEqual([]);
});

test('the test language: every text in brackets, so whatever shows without them is hard-coded', async ({ desks }) => {
  test.setTimeout(240_000);
  const owner = await desks('owner', false);
  // Every answer of the texts service comes back with each title and text in ⟦ ⟧ (placeholders still inside).
  await owner.context.route('**/api/common/messages?**', async (route) => {
    const res = await route.fetch();
    const body = await res.json();
    for (const m of Object.values<any>(body.data?.messages ?? {})) {
      m.text = `⟦${m.text}⟧`;
      if (m.title) m.title = `⟦${m.title}⟧`;
    }
    await route.fulfill({ response: res, json: body });
  });
  await owner.page.goto('/');
  await expect(owner.page.locator('.signin__title')).toHaveText(/^⟦.*⟧$/);
  const found = new Map<string, Set<string>>();
  const look = async (where: string) => {
    for (const t of await unbracketed(owner.page)) {
      if (!found.has(t)) found.set(t, new Set());
      found.get(t)!.add(where);
    }
  };
  await look('sign-in');
  await owner.signIn();
  for (const s of SCREENS) {
    await owner.page.goto(s.url);
    await settle(owner.page);
    await look(s.name);
  }
  const report = [...found].map(([t, w]) => `${t}    (${[...w].join(', ')})`).sort();
  await test.info().attach('text without brackets', { body: report.join('\n') || '(none)', contentType: 'text/plain' });
  expect(report, 'text on the screen that is not in the texts (hard-coded)').toEqual([]);
});

/**
 * Visible text and the accessible names (aria-label, title, placeholder) with Latin letters outside ⟦ ⟧. Left out:
 * what is data, not a caption: the shop's and the test's own names and codes (table cells, the signed-in user and branch),
 * key names (F9, Alt+Q, Esc), invoice and tag numbers, the language names, icons.
 */
function unbracketed(page: Page): Promise<string[]> {
  return page.evaluate(() => {
    const KEYS = /^(?:(?:Ctrl|Alt|Shift)\+)*(?:F\d{1,2}|Esc|Escape|Enter|Tab|Del|Delete|Insert|Ins|Home|End|PgUp|PgDn|Space|[A-Z0-9])$/;
    const out = new Set<string>();
    const check = (raw: string | null | undefined, el: Element) => {
      if (!raw) return;
      // Innermost first: a text can carry another text as a parameter (⟦Save the tag ⟦…⟧ first.⟧).
      let rest = raw;
      for (let before = ''; before !== rest;) {
        before = rest;
        rest = rest.replace(/⟦[^⟦⟧]*⟧/g, ' ');
      }
      rest = rest.trim();
      for (const piece of rest.split(/\s+|·|\/|,|\(|\)/)) {
        const w = piece.trim();
        if (!/[A-Za-z]{2,}/.test(w) || KEYS.test(w)) continue;
        if (/^[A-Z0-9-]*\d[A-Z0-9-]*$/i.test(w) && /\d/.test(w)) continue; // codes and numbers: MAIN/2026/000012, AU916
        if (el.closest('tbody, [data-cf-part=lines], [data-cf-field=user], [data-cf-field="cash.day"], [data-cf-field=language], mat-icon')) continue;
        out.add(w);
      }
    };
    const walk = document.createTreeWalker(document.body, NodeFilter.SHOW_TEXT);
    for (let n = walk.nextNode(); n; n = walk.nextNode()) {
      const el = n.parentElement!;
      if (!el.offsetParent || el.closest('script, style, mat-icon, .cf-print-host')) continue;
      check(n.textContent, el);
    }
    for (const el of Array.from(document.querySelectorAll('[aria-label], [title], [placeholder]'))) {
      if (!(el as HTMLElement).offsetParent) continue;
      for (const a of ['aria-label', 'title', 'placeholder']) check(el.getAttribute(a), el);
    }
    check(document.title, document.body);
    return [...out];
  });
}
