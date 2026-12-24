import { Page } from '@playwright/test';
import { Counter, Desk, expect, test } from './support/fixtures';
import { staff } from './support/env';
import { ScreenWatch } from './support/screen';
import { billIdOf, createdBy, draftsWithTag, prepare } from './support/setup';

/**
 * Two people, one browser (D14 "Two tabs, two people"). Tabs share one refresh cookie: when Ravi signs in in tab 2,
 * the cookie is his. Meena's tab 1 must never become Ravi, never send or repeat a request as him, never sign him out,
 * and keeps her bill on the screen until she is back.
 */

/**
 * Signs `who` in in this tab of a browser where someone else is signed in. The sign-in goes through the tab's own
 * request context (its cookies are the browser's), then the tab loads the app, which takes the session from that cookie
 * and writes cf_session, as the sign-in form would. (The form needs the tab's own "Sign in again" page for that; it is
 * tested in 09.)
 */
async function signInHere(page: Page, login: string, password: string, fullName: string) {
  const res = await page.request.post('/api/auth/login', { data: { loginName: login, password } });
  expect(res.ok(), `sign-in of ${login}`).toBe(true);
  await page.goto('/');
  await expect(page.locator('[data-cf-field=user]')).toContainText(fullName);
}

/** A second tab of the desk's browser, its console watched like the first. */
async function secondTab(desk: Desk, who: string) {
  const page = await desk.context.newPage();
  const watch = new ScreenWatch(page, who, test.info());
  return { page, watch };
}

test('Ravi signs in in a second tab: a save of Meena\'s that meets a 401 is never sent again as Ravi', async ({ desks }) => {
  const [tag] = await prepare('7910', ['1.515']);
  const meena = await desks('cashier1');
  const c = new Counter(meena);
  meena.watch.expectNetworkFailure(/status of 401/);
  await c.openNew();
  await c.scan(tag.tagNo);

  const { page: tab2, watch } = await secondTab(meena, 'cashier2');
  await signInHere(tab2, staff().cashier2.login, staff().cashier2.password, staff().cashier2.fullName);

  await c.page.bringToFront();
  // Her own access token is cut short (as the server does after a reset): the first hold meets a 401. Before the fix
  // the interceptor refreshed with Ravi's cookie and sent the same hold again, as Ravi, and it was held.
  let holds = 0;
  await c.page.route('**/api/sales/invoices/save', async (route) => {
    holds++;
    if (holds > 1) return route.continue();
    await route.fulfill({ status: 401, contentType: 'application/json', body: JSON.stringify({ success: false, messages: [] }) });
  });
  await c.scanBox.focus();
  await meena.key('F10');
  await expect.poll(() => holds).toBeGreaterThan(0);
  await c.page.waitForTimeout(1_500); // a repeat as Ravi would come within this time
  expect(await draftsWithTag(tag.id), 'nothing held, under anyone\'s name').toEqual([]);
  expect(holds, 'the hold was sent once, never again with Ravi\'s session').toBe(1);
  await expect(c.lineRow(tag.tagNo), 'the bill stays on the screen').toBeVisible();
  await expect(c.page).toHaveURL(/\/sales\/bill\/new/);

  // The tab says who is signed in now, and that it is still Meena's; the top bar still shows her.
  const banner = c.page.locator('[data-cf-part=sessionBanner]');
  await expect(banner).toContainText(staff().cashier2.fullName);
  await expect(banner).toContainText(staff().cashier1.fullName);
  // Her token is gone (dropped, never refreshed as Ravi): the top bar names nobody; the banner says who is who.
  await expect(c.page.locator('[data-cf-field=user]')).toHaveCount(0);
  await meena.watch.visit('another user signed in in tab 2');

  // Meena signs in again from the banner (a new tab, filled with HER login): her tab goes on by itself, and the bill
  // holds under her name. Ravi's tab now shows the banner instead.
  await c.page.unroute('**/api/sales/invoices/save');
  const opened = meena.context.waitForEvent('page');
  await banner.locator('[data-cf-action=signInAgain]').click();
  const again = await opened;
  await again.waitForLoadState();
  await expect(again.locator('[data-cf-field=loginName]')).toHaveValue(staff().cashier1.login);
  await again.locator('[data-cf-field=password]').fill(staff().cashier1.password);
  await again.keyboard.press('Enter');
  await again.waitForEvent('close', { timeout: 15_000 }).catch(() => undefined);
  await c.page.bringToFront();
  await expect(banner).toBeHidden();
  expect(await draftsWithTag(tag.id), 'nothing sent by itself').toEqual([]);
  await c.scanBox.focus();
  await meena.key('F10');
  await expect(c.page).toHaveURL(/\/sales\/bill\/\d+$/, { timeout: 30_000 });
  expect(await createdBy(billIdOf(c.page)), 'held under Meena\'s own name').toBe(staff().cashier1.login);
  await tab2.bringToFront();
  await expect(tab2.locator('[data-cf-part=sessionBanner]')).toContainText(staff().cashier1.fullName);
  watch.assertClean();
});

test('"Sign out" in the wrong tab is local: Ravi stays signed in and his bill can be held under his name', async ({ desks }) => {
  const [mine, his] = await prepare('7910', ['1.616', '1.717']);
  const meena = await desks('cashier1');
  const c = new Counter(meena);
  await c.openNew();
  await c.scan(mine.tagNo);

  // Ravi in tab 2 of the same browser, with a bill of his own.
  const { page: tab2, watch } = await secondTab(meena, 'cashier2');
  await signInHere(tab2, staff().cashier2.login, staff().cashier2.password, staff().cashier2.fullName);
  const ravi = new Counter(new Desk(meena.context, tab2, watch, 'cashier2', staff().cashier2.login, staff().cashier2.password));
  await ravi.openNew();
  await ravi.scan(his.tagNo);

  // Meena's tab: Sign out (and leave her unsaved bill).
  await c.page.bringToFront();
  await expect(c.page.locator('[data-cf-part=sessionBanner]')).toContainText(staff().cashier2.fullName);
  await c.page.locator('[data-cf-action=signOut]').click();
  const leave = c.page.locator('[data-cf-action=confirmOk]');
  if (await leave.isVisible({ timeout: 3_000 }).catch(() => false)) await leave.click();
  await expect(c.page.locator('[data-cf-field=loginName]')).toBeVisible();

  // Ravi is still signed in, his bill untouched, and it holds under his name.
  await tab2.bringToFront();
  await tab2.waitForTimeout(500);
  await expect(tab2.locator('[data-cf-field=user]')).toContainText(staff().cashier2.fullName);
  await expect(ravi.lineRow(his.tagNo)).toBeVisible();
  await ravi.scanBox.focus();
  await tab2.keyboard.press('F10');
  await expect(tab2, 'held').toHaveURL(/\/sales\/bill\/\d+$/, { timeout: 30_000 });
  expect(await createdBy(billIdOf(tab2))).toBe(staff().cashier2.login);
  await expect(tab2.locator('[data-cf-part=sessionBanner]')).toHaveCount(0);
  watch.assertClean();
});

test('the same person in two tabs works as before, sign-out included', async ({ desks }) => {
  const [tag] = await prepare('7910', ['1.818']);
  const meena = await desks('cashier1');
  const { page: tab2, watch } = await secondTab(meena, 'cashier1 tab 2');
  await tab2.goto('/sales/bill/new'); // the same browser: signed in from the shared cookie
  const two = new Counter(new Desk(meena.context, tab2, watch, 'cashier1', meena.login, meena.password));
  await expect(two.scanBox).toBeFocused();
  await two.scan(tag.tagNo);
  await tab2.keyboard.press('F10');
  await expect(tab2).toHaveURL(/\/sales\/bill\/\d+$/, { timeout: 30_000 });
  expect(await createdBy(billIdOf(tab2))).toBe(meena.login);
  await expect(tab2.locator('[data-cf-part=sessionBanner]')).toHaveCount(0);
  await expect(meena.page.locator('[data-cf-part=sessionBanner]')).toHaveCount(0);

  // Sign-out in tab 1 signs out tab 2 too (one session).
  await meena.page.bringToFront();
  await meena.page.locator('[data-cf-action=signOut]').click();
  await expect(meena.page.locator('[data-cf-field=loginName]')).toBeVisible();
  await tab2.bringToFront();
  await expect(tab2.locator('[data-cf-field=loginName]')).toBeVisible();
  watch.assertClean();
});
