// Reads the JSON of `dotnet list <sln> package --vulnerable --include-transitive --format json` and decides.
// That command exits 0 even when it finds vulnerable packages, so the decision is made here.
//   node dotnet-vuln-check.mjs <vulnerable.json> <packages.json> [--summary <file>]
// <packages.json> is `dotnet list <sln> package --include-transitive --format json` (no --vulnerable): every
// project listed there must also be in the vulnerable report, so a project that silently drops out of the check
// is a failure, not "all fine".
// Rule: a project whose name ends in ".Tests" (never shipped) is only reported; any other project fails from High.
// Exit: 0 = nothing at or above the limit; 1 = a High or Critical in a shipped project; 2 = the check could not
// run (missing or unreadable output, a problem reported by dotnet, a project missing).
import { readFileSync, appendFileSync } from 'node:fs';
import { basename } from 'node:path';

const args = process.argv.slice(2);
const summaryAt = args.indexOf('--summary');
const summaryFile = summaryAt >= 0 ? args.splice(summaryAt, 2)[1] : null;
const [vulnFile, packagesFile] = args;
const RANK = { low: 1, moderate: 2, high: 3, critical: 4 };
const FAIL_FROM = RANK.high;

const out = [];
const say = (line = '') => { console.log(line); out.push(line); };
function cannotRun(msg) {
  say(`### NuGet packages: CHECK FAILED`);
  say(`The check could not run, so nothing is known about the packages: ${msg}`);
  finish(2);
}
function finish(code) {
  if (summaryFile) appendFileSync(summaryFile, out.join('\n') + '\n\n');
  process.exit(code);
}
function readJson(file, what) {
  if (!file) cannotRun(`no ${what} file given`);
  let text;
  try { text = readFileSync(file, 'utf8'); } catch (e) { cannotRun(`${what}: ${e.message}`); }
  if (!text.trim()) cannotRun(`${what} is empty (dotnet printed no JSON: no network?)`);
  try { return JSON.parse(text); } catch (e) { cannotRun(`${what} is not JSON: ${e.message}`); }
}
const projectName = (p) => basename(String(p.path ?? '').replace(/\\/g, '/')).replace(/\.csproj$/i, '');

const vuln = readJson(vulnFile, 'vulnerable report');
const pkgs = readJson(packagesFile, 'package list');
if (vuln.version !== 1) cannotRun(`unknown report version ${JSON.stringify(vuln.version)}`);
if (!String(vuln.parameters ?? '').includes('--vulnerable')) cannotRun('the report was not made with --vulnerable');
if (!String(vuln.parameters ?? '').includes('--include-transitive')) cannotRun('the report was not made with --include-transitive');
if (!Array.isArray(vuln.sources) || vuln.sources.length === 0) cannotRun('the report names no package source to check against');
if (!Array.isArray(vuln.projects) || vuln.projects.length === 0) cannotRun('the report lists no project');
// Any problem dotnet reports (unreachable source, no vulnerability data, project not restored) makes the result
// unreliable. Failing on all of them is the safe side.
const problems = [...(vuln.problems ?? []), ...vuln.projects.flatMap((p) => p.problems ?? [])];
if (problems.length) cannotRun(problems.map((p) => `${p.level ?? '?'}: ${p.text ?? JSON.stringify(p)}`).join('; '));

const inReport = new Set(vuln.projects.map(projectName));
for (const p of pkgs.projects ?? []) {
  if (!inReport.has(projectName(p))) cannotRun(`project ${projectName(p)} is in the package list but not in the vulnerable report`);
}
if ((pkgs.projects ?? []).length === 0) cannotRun('the package list has no project');

const findings = [];
for (const p of vuln.projects) {
  const name = projectName(p);
  const shipped = !/\.Tests$/i.test(name);
  for (const fw of p.frameworks ?? []) {
    for (const [kind, list] of [['direct', fw.topLevelPackages], ['transitive', fw.transitivePackages]]) {
      for (const pkg of list ?? []) {
        for (const v of pkg.vulnerabilities ?? []) {
          const rank = RANK[String(v.severity).toLowerCase()];
          if (!rank) cannotRun(`unknown severity ${JSON.stringify(v.severity)} for ${pkg.id}`);
          findings.push({ name, shipped, framework: fw.framework, kind, id: pkg.id,
            version: pkg.resolvedVersion, severity: v.severity, rank, url: v.advisoryurl ?? '' });
        }
      }
    }
  }
}

const failing = findings.filter((f) => f.shipped && f.rank >= FAIL_FROM);
say(`### NuGet packages: ${failing.length ? `FAILED (${failing.length} High/Critical in shipped code)` : 'passed'}`);
say(`Projects checked: ${[...inReport].join(', ')}. Shipped projects fail from High; *.Tests projects are only reported.`);
if (findings.length === 0) {
  say('No known vulnerable package (direct or transitive).');
} else {
  say('');
  say('| Project | Package | Version | Kind | Severity | Decides | Advisory |');
  say('|---|---|---|---|---|---|---|');
  for (const f of findings.sort((a, b) => b.rank - a.rank)) {
    const decides = f.shipped ? (f.rank >= FAIL_FROM ? '**fails**' : 'reported') : 'reported (test only)';
    say(`| ${f.name} | ${f.id} | ${f.version} | ${f.kind} | ${f.severity} | ${decides} | ${f.url} |`);
  }
}
finish(failing.length ? 1 : 0);
