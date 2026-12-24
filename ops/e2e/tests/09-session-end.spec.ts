import { randomBytes } from 'node:crypto';
import { Counter, expect, knownBug, test } from './support/fixtures';
import { Api } from './support/api';
import { draftsWithTag, prepare } from './support/setup';

/**
 * The sign-in ends in the middle of a bill (here: the owner resets the cashier's password, which ends every session of
 * that login). Is the half-made bill lost?
 *
 * KNOWN BUG (medium): the counter keeps the bill on screen ("Keep editing"), but after the cashier signs in again in
 * another tab of the same browser, the bill's tab still sends the old, ended session: every hold answers 401, so the bill
 * can never be saved and is lost. (session.service follows the other tab's sign-OUT through the storage event, not its
 * sign-in.) Expected: once signed in again, the kept bill can be held. A login of its own, so other tests keep theirs.
 */
test('sign-in ends in the middle of a bill: the bill is kept and can be held after signing in again', async ({ desks }) => {
  const reached = knownBug('a bill kept after the session ended cannot be saved even after signing in again (401)');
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

  // Signing in again, in a second tab of the same browser (the bill's tab keeps the bill).
  const tab = await desk.context.newPage();
  await tab.goto('/');
  await expect(tab.locator('[data-cf-field=loginName]')).toBeVisible();
  await tab.locator('[data-cf-field=loginName]').fill(login);
  await tab.locator('[data-cf-field=password]').fill(second);
  await tab.keyboard.press('Enter');
  await expect(tab.locator('[data-cf-field=loginName]')).toBeHidden();
  await tab.close();

  // Back on the bill: hold it.
  await p.bringToFront();
  await c.scanBox.focus();
  reached();
  await c.desk.key('F10');
  await expect(p, 'the kept bill is held after signing in again').toHaveURL(/\/sales\/bill\/\d+$/, { timeout: 30_000 });
  expect(await draftsWithTag(tag.id)).toHaveLength(1);
});
