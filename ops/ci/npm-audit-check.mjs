// Reads two saved `npm audit --json` outputs and decides.
//   node npm-audit-check.mjs <shipped.json> <all.json> [--summary <file>]
// <shipped.json> = `npm audit --omit=dev --json`: the packages in `dependencies`, the ones the Angular build puts into
//   the shop's browser. They fail from "high".
// <all.json> = `npm audit --json`: everything. What is not in <shipped.json> is a build or lint tool (it never
//   reaches the browser): only reported.
// npm audit exits non-zero when it finds anything, so its exit code says nothing; this script reads the JSON.
// Exit: 0 = no high/critical in shipped packages; 1 = there is one; 2 = the check could not run (no network,
// npm error, unreadable output).
import { readFileSync, appendFileSync } from 'node:fs';

const args = process.argv.slice(2);
const summaryAt = args.indexOf('--summary');
const summaryFile = summaryAt >= 0 ? args.splice(summaryAt, 2)[1] : null;
const [shippedFile, allFile] = args;
const RANK = { info: 0, low: 1, moderate: 2, high: 3, critical: 4 };
const FAIL_FROM = RANK.high;

const out = [];
const say = (line = '') => { console.log(line); out.push(line); };
function finish(code) {
  if (summaryFile) appendFileSync(summaryFile, out.join('\n') + '\n\n');
  process.exit(code);
}
function cannotRun(msg) {
  say('### npm packages: CHECK FAILED');
  say(`The check could not run, so nothing is known about the packages: ${msg}`);
  finish(2);
}
function readAudit(file, what) {
  if (!file) cannotRun(`no ${what} file given`);
  let text;
  try { text = readFileSync(file, 'utf8'); } catch (e) { cannotRun(`${what}: ${e.message}`); }
  if (!text.trim()) cannotRun(`${what} is empty`);
  let j;
  try { j = JSON.parse(text); } catch (e) { cannotRun(`${what} is not JSON: ${e.message}`); }
  if (j.error) cannotRun(`${what}: npm error ${j.error.code ?? ''} ${j.error.summary ?? ''}`.trim());
  if (j.auditReportVersion !== 2) cannotRun(`${what}: unknown auditReportVersion ${JSON.stringify(j.auditReportVersion)}`);
  const counts = j.metadata?.vulnerabilities;
  if (!counts || typeof counts.total !== 'number') cannotRun(`${what} has no metadata.vulnerabilities`);
  if (!j.vulnerabilities || typeof j.vulnerabilities !== 'object') cannotRun(`${what} has no vulnerabilities map`);
  // The counts and the list must agree, or the output is not what this script understands.
  if (Object.keys(j.vulnerabilities).length !== counts.total)
    cannotRun(`${what}: ${counts.total} counted but ${Object.keys(j.vulnerabilities).length} listed`);
  for (const [name, v] of Object.entries(j.vulnerabilities))
    if (!(String(v.severity) in RANK)) cannotRun(`${what}: unknown severity ${JSON.stringify(v.severity)} for ${name}`);
  return j;
}

const shipped = readAudit(shippedFile, 'audit of shipped packages (--omit=dev)');
const all = readAudit(allFile, 'audit of all packages');

const advisories = (v) => (v.via ?? []).filter((x) => typeof x === 'object')
  .map((x) => x.url ?? x.title).filter(Boolean);
const rows = [];
for (const [name, v] of Object.entries(all.vulnerabilities)) {
  if (name in shipped.vulnerabilities) continue;
  rows.push({ name, severity: v.severity, shipped: false, direct: v.isDirect, adv: advisories(v), via: v.via });
}
for (const [name, v] of Object.entries(shipped.vulnerabilities))
  rows.push({ name, severity: v.severity, shipped: true, direct: v.isDirect, adv: advisories(v), via: v.via });

const failing = rows.filter((r) => r.shipped && RANK[r.severity] >= FAIL_FROM);
const count = (list) => Object.entries(list).filter(([, n]) => n > 0 && typeof n === 'number')
  .map(([k, n]) => `${n} ${k}`).filter((s) => !s.endsWith(' total')).join(', ') || 'none';
say(`### npm packages: ${failing.length ? `FAILED (${failing.length} high/critical in shipped packages)` : 'passed'}`);
say(`Shipped (dependencies, reach the browser; fail from high): ${count(shipped.metadata.vulnerabilities)}.`);
say(`Build and lint tools (devDependencies only, reported): ${rows.filter((r) => !r.shipped).length} package(s).`);
if (rows.length) {
  say('');
  say('| Package | Severity | Shipped | Direct | Decides | Advisories / via |');
  say('|---|---|---|---|---|---|');
  for (const r of rows.sort((a, b) => RANK[b.severity] - RANK[a.severity] || a.name.localeCompare(b.name))) {
    const decides = r.shipped ? (RANK[r.severity] >= FAIL_FROM ? '**fails**' : 'reported') : 'reported (tool only)';
    const via = r.adv.length ? r.adv.join(' ') : (r.via ?? []).filter((x) => typeof x === 'string').join(', ');
    say(`| ${r.name} | ${r.severity} | ${r.shipped ? 'yes' : 'no'} | ${r.direct ? 'yes' : 'no'} | ${decides} | ${via} |`);
  }
}
finish(failing.length ? 1 : 0);
