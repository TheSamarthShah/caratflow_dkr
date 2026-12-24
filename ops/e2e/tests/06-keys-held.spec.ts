import { Counter, expect, expectStrip, knownBug, Ledger, readStrip, test } from './support/fixtures';
import { billsWithTag, prepare } from './support/setup';

/**
 * F9 (post) and F4 (void) held down or hit very fast: a key that repeats must never post or void on its own, and never
 * twice. Playwright's keyboard.down() on a key already down sends a repeat (KeyboardEvent.repeat = true), as a held key
 * does in Chrome.
 */
async function hold(c: Counter, key: string, repeats = 12) {
  for (let i = 0; i < repeats; i++) await c.page.keyboard.down(key);
  await c.page.keyboard.up(key);
}

test('F9 held down opens the confirm panel only; F4 held down opens the void panel only; one bill, one refund', async ({ desks }) => {
  const [tag] = await prepare('7700', ['4.040']);
  const manager = await desks('manager');
  const before = await readStrip(manager);
  const c = new Counter(await desks('cashier1'));
  const p = c.page;

  const net = await c.ready([tag.tagNo]);
  await hold(c, 'F9');
  await expect(c.page.locator('.bill-layout[aria-busy=true]')).toHaveCount(0, { timeout: 30_000 });
  await expect(c.prompt).toBeVisible();
  await expect(c.prompt).toBeFocused();
  await c.desk.watch.visit('F9 held');
  await expect(c.posted).toBeHidden();
  expect(await billsWithTag(tag.tagNo), 'a held F9 posts nothing').toEqual([]);

  await c.confirmPost(); // one more, deliberate F9

  await hold(c, 'F4');
  const reason = p.locator('[data-cf-part=void] [id$="-reason-input"]');
  await expect(reason).toBeFocused();
  await expect(reason).toHaveValue('');
  await expect(p.locator('[data-cf-field=postedStatus]')).toHaveText(/Posted/);
  await c.desk.type('Held key test');
  await hold(c, 'F4');
  await c.waitVoided();
  expect((await billsWithTag(tag.tagNo)).map((b) => b.status)).toEqual(['VOID']);

  const l = new Ledger();
  l.sale(net, { CASH: net });
  l.void(net, { CASH: net });
  expectStrip(before, await readStrip(manager), l);
});

test('F9 hit six times fast: one bill, posted once', async ({ desks }) => {
  const [tag] = await prepare('7700', ['5.005']);
  const manager = await desks('manager');
  const before = await readStrip(manager);
  const c = new Counter(await desks('cashier1'));

  const net = await c.ready([tag.tagNo]);
  for (let i = 0; i < 6; i++) await c.desk.key('F9');
  await c.waitPosted();
  await c.desk.watch.visit('F9 x6', { focus: c.posted });
  expect((await billsWithTag(tag.tagNo)).map((b) => b.status)).toEqual(['POSTED']);

  const l = new Ledger();
  l.sale(net, { CASH: net });
  expectStrip(before, await readStrip(manager), l);
});

/**
 * A held key whose repeats carry no repeat flag (remote desktop, some USB keyboards and barcode-scanner wedges send plain
 * key-downs): Chrome DevTools keeps sending F9 key-downs with autoRepeat false and no key-up, as long as the key is down.
 *
 * KNOWN BUG (medium): the bill posts. The first key-down opens the confirm panel, the next one confirms it: the posting
 * shortcut ignores only events flagged as repeats, while the void's second F4 waits for the key to be let go. A cashier
 * on such a keyboard who rests a finger on F9 posts a bill they meant only to look at in the confirm panel.
 */
test('F9 held where the repeats carry no repeat flag: still not posted without a second, deliberate press', async ({ desks }) => {
  const [tag] = await prepare('7700', ['5.505']); // under ₹50,000: more cash needs a phone number first
  const c = new Counter(await desks('cashier1'));
  const reached = knownBug('F9 held where repeats carry no repeat flag posts the bill without a second press');
  await c.ready([tag.tagNo]);

  const cdp = await c.page.context().newCDPSession(c.page);
  const f9 = { key: 'F9', code: 'F9', windowsVirtualKeyCode: 120, nativeVirtualKeyCode: 120 };
  const down = () => cdp.send('Input.dispatchKeyEvent', { type: 'keyDown', autoRepeat: false, ...f9 });
  // The key stays down: key-downs keep coming until the confirm panel (or a posted bill) is on screen, then five more.
  await expect.poll(async () => {
    await down();
    return (await c.prompt.isVisible()) || (await c.posted.isVisible());
  }, { message: 'the confirm panel opens while F9 is held', intervals: [30] }).toBe(true);
  reached();
  for (let i = 0; i < 5; i++) await down();
  await cdp.send('Input.dispatchKeyEvent', { type: 'keyUp', ...f9 });
  // A post under way marks the bill busy: wait until it is not.
  await expect(c.page.locator('.bill-layout[aria-busy=true]')).toHaveCount(0, { timeout: 30_000 });
  await c.desk.watch.visit('F9 held, no repeat flag');

  // Expected: the confirm panel, nothing posted (as the void's second F4 waits for the key to be let go).
  await expect(c.prompt).toBeVisible();
  await expect(c.posted).toBeHidden();
  expect(await billsWithTag(tag.tagNo), 'nothing posted').toEqual([]);
  await c.desk.key('Escape');
  await expect(c.prompt).toBeHidden();
});
