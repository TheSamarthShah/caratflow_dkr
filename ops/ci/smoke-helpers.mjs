// Helpers for ops/ci/smoke.sh: Node only (no jq on every machine), no packages.
//   node smoke-helpers.mjs check-config <compose-config.json> <cert dir>   merged config is all cfci2; prints the names to check
//   node smoke-helpers.mjs get <file.json> <dot.path>                       prints one value; exit 1 if it is missing
//   node smoke-helpers.mjs redact <env file> [extra secret ...]             stdin → stdout with every secret value hidden
//   node smoke-helpers.mjs overlaps <cidr> <cidr> ...                       exit 0 if the first overlaps any other, else 1
import { readFileSync } from 'node:fs';

const [cmd, ...args] = process.argv.slice(2);
const fail = (msg) => { console.error(`smoke-helpers: ${msg}`); process.exit(1); };

function checkConfig(file, certDir) {
  const cfg = JSON.parse(readFileSync(file, 'utf8'));
  const problems = [];
  const names = [];
  const wanted = { db: 'cfci2_db', migrate: 'cfci2_migrate', api: 'cfci2_api', ui: 'cfci2_ui' };
  for (const [svc, name] of Object.entries(wanted)) {
    const s = cfg.services?.[svc];
    if (!s) { problems.push(`service ${svc} is missing`); continue; }
    if (s.container_name !== name) problems.push(`${svc}: container_name is ${s.container_name}, expected ${name}`);
    names.push(`container ${s.container_name}`);
    if (svc !== 'db') {
      if (!/^cfci2-caratflow:/.test(s.image ?? '')) problems.push(`${svc}: image ${s.image} is not a cfci2 test image`);
      if (s.pull_policy !== 'never') problems.push(`${svc}: pull_policy must be never`);
    }
    for (const p of s.ports ?? []) {
      if (p.host_ip !== '127.0.0.1') problems.push(`${svc}: port ${p.published} is published on ${p.host_ip || 'all interfaces'}`);
      names.push(`port ${p.published}`);
    }
    for (const v of s.volumes ?? []) {
      if (v.type === 'bind') {
        const norm = (x) => String(x).replace(/\\/g, '/').replace(/\/+$/, '').toLowerCase();
        if (norm(v.source) !== norm(certDir)) problems.push(`${svc}: unexpected bind mount ${v.source}`);
      } else if (v.type === 'volume' && cfg.volumes?.[v.source]?.name !== `cfci2_${v.source}`) {
        problems.push(`${svc}: volume ${v.source} is not named cfci2_${v.source}`);
      }
    }
  }
  // Anything else that would start with `up db migrate api ui` (depends_on) must be cfci2 too.
  for (const [svc, s] of Object.entries(cfg.services ?? {})) {
    if (!(svc in wanted) && s.container_name && !s.container_name.startsWith('cfci2_'))
      problems.push(`${svc}: container_name ${s.container_name}`);
  }
  for (const [key, v] of Object.entries(cfg.volumes ?? {})) {
    if (!String(v.name).startsWith('cfci2_')) problems.push(`volume ${key} is named ${v.name}`);
    names.push(`volume ${v.name}`);
  }
  for (const [key, n] of Object.entries(cfg.networks ?? {})) {
    if (!String(n.name).startsWith('cfci2_')) problems.push(`network ${key} is named ${n.name}`);
    names.push(`network ${n.name}`);
  }
  if (problems.length) fail(`the merged compose config is not isolated:\n  - ${problems.join('\n  - ')}`);
  console.log(names.join('\n'));
}

function get(file, path) {
  let v = JSON.parse(readFileSync(file, 'utf8'));
  for (const k of path.split('.')) v = v?.[k];
  if (v === undefined || v === null) fail(`${path} not found in ${file}`);
  console.log(typeof v === 'object' ? JSON.stringify(v) : String(v));
}

function redact(envFile, extra) {
  const secrets = [...extra];
  for (const line of readFileSync(envFile, 'utf8').split(/\r?\n/)) {
    const m = /^([A-Za-z_][A-Za-z0-9_]*)=(.*)$/.exec(line);
    if (m && /PASSWORD|PASSWD|SECRET|TOKEN|KEY/.test(m[1])) secrets.push(m[2]);
  }
  // Longest first, so a secret that contains another is hidden whole. Short values ("1") are not secrets.
  const list = secrets.filter((s) => s.length >= 8).sort((a, b) => b.length - a.length);
  let text = readFileSync(0, 'utf8');
  for (const s of list) text = text.split(s).join('[hidden]');
  process.stdout.write(text);
}

function parseCidr(c) {
  const m = /^(\d+)\.(\d+)\.(\d+)\.(\d+)\/(\d+)$/.exec(c);
  if (!m) return null; // IPv6 or malformed: not comparable with an IPv4 subnet
  const ip = ((+m[1] << 24) >>> 0) + (+m[2] << 16) + (+m[3] << 8) + +m[4];
  const bits = +m[5];
  const size = 2 ** (32 - bits);
  const start = Math.floor(ip / size) * size;
  return [start, start + size - 1];
}

function overlaps(first, others) {
  const a = parseCidr(first);
  if (!a) fail(`not an IPv4 CIDR: ${first}`);
  for (const o of others) {
    const b = parseCidr(o);
    if (b && a[0] <= b[1] && b[0] <= a[1]) { console.log(o); process.exit(0); }
  }
  process.exit(1);
}

switch (cmd) {
  case 'check-config': checkConfig(args[0], args[1]); break;
  case 'get': get(args[0], args[1]); break;
  case 'redact': redact(args[0], args.slice(1)); break;
  case 'overlaps': overlaps(args[0], args.slice(1)); break;
  default: fail(`unknown command ${cmd}`);
}
