# Browser e2e tests (the counter, end to end)

Playwright drives the real app as in production (NGINX + UI + API + PostgreSQL, built from this checkout) the way a
cashier does: Chromium at 1366×768, keyboard first. Data is set up through the app's screens or its API, never SQL.

```bash
bash ops/e2e/run.sh            # build, start, create client E2ESHOP, run every test, clean up (also after a failure)
bash ops/e2e/run.sh up         # build and start only, keep it running
bash ops/e2e/run.sh test [-- <playwright args>]   # run tests against the running stack, e.g. -- tests/03-two-counters.spec.ts
bash ops/e2e/run.sh --cleanup  # remove what `up` left
```

Needs Docker, Node 20+, bash, openssl. Everything it makes is named `cfe2e*` (compose project, containers, volumes,
networks, images `cfe2e-caratflow:*`), listens on 127.0.0.1:38280/38643, subnet 172.31.232.0/24; it refuses to start
if any of these exist or collide, and removes only those. Throwaway passwords and certificates live in a temp folder
outside the repo; `.env`, the dev stack and other containers are never touched. Set `CFE2E_BUILD=0` to reuse built images.

Results: `test-results/` (screenshot of every screen in `screens/`, the stack's redacted log, `results.json`) and
`playwright-report/`. A **known bug** is a test marked `test.fail` (`knownBug()`): it states what should happen and
passes while the app still fails that check; `lib/known-bugs.mjs` makes sure it failed at the bug's own check. When the
bug is fixed, that test turns red: remove its `knownBug()` line.

| Spec | What |
|---|---|
| 01 | The day by keyboard only: shop details, rate, three pieces, bill, post, list, print, void with refund, resale |
| 02 | The same bill by mouse only (no Enter); the manager reads the day's money, the cashier is shown it is hidden (D21) |
| 03 | Two counters post the same piece / void the same bill at the same moment |
| 04 | Answers to save, post and void lost once |
| 05 | Rate changes between hold and post |
| 06 | F9 / F4 held down or hit fast (also repeats without the repeat flag) |
| 07 | Back, reload, closing the tab with a half-made bill |
| 08 | A cashier types the addresses of manager screens: never the cost price |
| 09 | The sign-in ends in the middle of a bill: Keep editing, Sign in again in a new tab, the bill held under the same name |
| 10 | Small bugs that were found here, now fixed: texts in words, the cursor, F6 on the bills list, screens a cashier may not open |
| 11 | Two people in one browser: another user signs in in a second tab; sign-out in the wrong tab; the same person in two tabs |
| 12 | A bill with old gold taken in (valued at the fine gold's buy rate) and the rest paid by card with its slip number; money read as the manager. Then the second weighing (D22): the one who took the packet can't, a second cashier weighs it blind, the difference needs a reason, the manager sees both in the book. Then the packet goes to a refiner, a bar comes back with a loss, and the second cashier weighs the bar |
| 13 | An estimate: saved, printed, turned into a bill of one of its two pieces, "Part sold"; money read as the manager |
| 14 | A stock count day: two windows, a lost connection, a piece sold meanwhile, one missing; the cashier sees nothing expected |
| 15 | A day close (D21): opening money, a cash bill, a UPI bill, a void, an expense, cash to a supplier (the cashier is told how many payments, not how much); the cashier counts wrong, then right; the owner sees both counts and closes; a bill and an entry after the closing ("After the closing"). Runs after every other money test: it closes today. Late cash on the NEXT closing needs tomorrow, which the real clock can't give: CashDayTests covers it |
| 16 | Tag labels by keyboard: set up the label, test label, many labels from the list (Enter prints nothing), one from the tag page, one while the next piece is typed, and the reprints in a count's result (D26) |
| 17 | A supplier's bill by keyboard (refused while it differs from the paper's total), two pieces tagged from it with their cost, the missing third closed with a reason, the supplier's account; a cashier finds no such page |
| 18 | A supplier paid by keyboard: ₹12,000 of a bill in cash (warning above ₹10,000), the voucher printed twice, the rest from the due list by post-dated cheque, the payments list, the cash taken back, and the closed day with both rows marked "After the closing"; a cashier finds no such pages |
| 19 | Goods back to a supplier by keyboard: two pieces without a tag and a tagged one, weighed, with less agreed than paid; the paper printed twice; the supplier's credit note with another GST than ours; the bill whose pieces are all explained; money back in cash on the closed day; a second return taken back; a cashier finds no such pages |

Every money test compares the posted-bills strip (sales, received, given back, in the drawer) before and after with
what the test did. Every test fails on a console error or a text key shown without its text.

## On GitHub

`.github/workflows/e2e.yml` runs the same script on every push to main, on branches named `e2e/...`, and by hand (Actions, Browser tests, Run workflow).
After a failure its screenshots, traces and log are kept there for 7 days (`e2e-results`).

One difference from production: `run.sh` raises NGINX's limit of sign-in requests per address in a copy of `Ui/nginx.conf`, because all the
counters of the tests share one address and a fast machine signs in more often than one a second.
