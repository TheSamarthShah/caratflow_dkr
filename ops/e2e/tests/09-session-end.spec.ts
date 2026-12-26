import { randomBytes } from 'node:crypto';
import { Counter, expect, test } from './support/fixtures';
import { Api } from './support/api';
import { billIdOf, createdBy, draftsWithTag, prepare } from './support/setup';

/**
 * The sign-in ends in the middle of a bill (here: the owner resets the cashier's password, which ends every session of
 * that login). Is the half-made bill lost?
 *
 * The counter keeps the bill on screen ("Keep editing"); a banner offers "Sign in again", which opens the sign-in in a
 * new tab. Once the same person signs in there, the bill's tab goes on by itself and F10 holds the bill, under that
 * person's name. (Before the fix the tab kept the ended session: every hold answered 401.) A login of its own, so other
 * tests keep theirs.
 */
test('sign-in ends in the middle of a bill: the bill is kept and can be held after signing in again', async ({ desks }) => {
  const [tag] = await prepare('7900', ['2.222']);
  const login = `e2e.late${randomBytes(2).toString('hex')}`;
  const first = `E2e-${randomBytes(8).toString('hex')}`;
  const second = `E2e-${randomBytes(8).toString('hex')}`;
  const owner = await Api.owner();
  await owner.addStaff(login, 'Late Shift Cashier', 'CASHIER', first);

  const desk = await desks('cashier1', true, { login, password: first });
  const c = new Counter(desk);
  const p = c.page;
  c.desk.watch.expectNetworkFailure(/status of 401/);
  await c.openNew();
  await c.scan(tag.tagNo);
  await c.walkIn('Session Testbuyer', '9876500077', '7 Made-up Lane');

  // A token's time has whole seconds, and one issued in the same second as the reset stays valid (UserStatusMiddleware). So
  // that second must be over: no person resets a password within a second of the sign-in.
  const signedIn = Math.floor(Date.now() / 1000);
  await expect.poll(() => Math.floor(Date.now() / 1000)).toBeGreaterThan(signedIn);
  // The owner resets the password: the cashier's session ends. The cashier then sets the new password.
  const temp = await owner.resetPassword(login);
  await Api.setFirstPassword(login, temp, second);
  await owner.dispose();

  await c.desk.key('F10');
  // The app says the session ended and asks before the bill goes; the cursor on "keep editing".
  const keep = p.locator('[data-cf-action=confirmCancel]');
  await expect(keep).toBeFocused({ timeout: 30_000 });
  await c.desk.watch.visit('session ended mid-bill', { focus: keep });
  await c.desk.key('Enter');
  await expect(c.lineRow(tag.tagNo)).toBeVisible();

  // The banner says the sign-in ended and offers to sign in again, in a new tab (the bill's tab keeps the bill).
  const banner = p.locator('[data-cf-part=sessionBanner]');
  await expect(banner).toBeVisible();
  await c.desk.watch.visit('sign-in ended, bill kept');
  const opened = desk.context.waitForEvent('page');
  await banner.locator('[data-cf-action=signInAgain]').click();
  const tab = await opened;
  await tab.waitForLoadState();
  expect(new URL(tab.url()).search, 'no login name in the address').toBe('?again=1');
  const loginBox = tab.locator('[data-cf-field=loginName]');
  await expect(loginBox).toBeVisible();
  await expect(loginBox, 'the form fills in this tab\'s login').toHaveValue(login);
  await tab.locator('[data-cf-field=password]').fill(second);
  const closed = tab.waitForEvent('close', { timeout: 15_000 }).then(() => true, () => false);
  await tab.keyboard.press('Enter');
  if (!(await closed)) await expect(loginBox).toBeHidden(); // a browser may refuse to close it: then it shows the menu

  // Back on the bill: it went on by itself; F10 holds it, under the cashier's own name. Nothing was sent by itself.
  await p.bringToFront();
  await expect(banner).toBeHidden();
  expect(await draftsWithTag(tag.id), 'nothing held by itself').toEqual([]);
  await c.scanBox.focus();
  await c.desk.key('F10');
  await expect(p, 'the kept bill is held after signing in again').toHaveURL(/\/sales\/bill\/\d+$/, { timeout: 30_000 });
  expect(await draftsWithTag(tag.id)).toHaveLength(1);
  expect(await createdBy(billIdOf(p)), 'held under the cashier\'s own name').toBe(login);
});
