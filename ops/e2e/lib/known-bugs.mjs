// After a run: every known-bug test (test.fail) must have failed AT the check that shows its bug (annotation
// "reached"), not on the way there. Otherwise a broken step would pass as "the known bug". Also lists them for the report.
// Usage: node lib/known-bugs.mjs test-results/results.json
import { readFileSync } from 'node:fs';

const report = JSON.parse(readFileSync(process.argv[2], 'utf8'));
let bad = 0;
const walk = (suite, file) => {
  for (const s of suite.suites ?? []) walk(s, s.file ?? file);
  for (const spec of suite.specs ?? []) {
    for (const t of spec.tests ?? []) {
      if (t.expectedStatus !== 'failed') continue;
      const r = t.results.at(-1);
      const reached = (r?.annotations ?? t.annotations ?? []).some((a) => a.type === 'reached');
      const what = (t.annotations ?? []).find((a) => a.type === 'fail')?.description ?? spec.title;
      const ok = r?.status === 'failed' && reached;
      if (!ok) bad++;
      console.log(`${ok ? 'known bug confirmed' : 'NOT CONFIRMED     '}  ${file}: ${what}` +
        (ok ? '' : ` (status ${r?.status}, reached the bug's check: ${reached})`));
    }
  }
};
for (const s of report.suites) walk(s, s.file);
process.exit(bad ? 1 : 0);
