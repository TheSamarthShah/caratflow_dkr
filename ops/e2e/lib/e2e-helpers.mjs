// Helpers for ops/e2e/run.sh: Node only, no packages.
//   node e2e-helpers.mjs check-config <compose-config.json> <allowed bind mount> ... merged config is all cfe2e; prints the names to check
//   node e2e-helpers.mjs redact <env file> [extra secret ...]             stdin → stdout with every secret value hidden
//   node e2e-helpers.mjs overlaps <cidr> <cidr> ...                       exit 0 if the first overlaps any other, else 1
//   node e2e-helpers.mjs status <url> <ca cert.pem>                        prints the HTTP status (000 = no answer), TLS checked
// (The same checks as ops/ci/smoke-helpers.mjs, for the cfe2e prefix; that file is CI's and stays untouched.)
import { readFileSync } from 'node:fs';
import https from 'node:https';

const PREFIX = 'cfe2e';
const [cmd, ...args] = process.argv.slice(2);
const fail = (msg) => { console.error(`e2e-helpers: ${msg}`); process.exit(1); };

function checkConfig(file, ...allowedBinds) {
  const cfg = JSON.parse(readFileSync(file, 'utf8'));
  const problems = [];
  const names = [];
  const wanted = { db: `${PREFIX}_db`, migrate: `${PREFIX}_migrate`, api: `${PREFIX}_api`, ui: `${PREFIX}_ui` };
  for (const [svc, name] of Object.entries(wanted)) {
    const s = cfg.services?.[svc];
    if (!s) { problems.push(`service ${svc} is missing`); continue; }
    if (s.container_name !== name) problems.push(`${svc}: container_name is ${s.container_name}, expected ${name}`);
    names.push(`container ${s.container_name}`);
    if (svc !== 'db') {
      if (!new RegExp(`^${PREFIX}-caratflow:`).test(s.image ?? '')) problems.push(`${svc}: image ${s.image} is not a ${PREFIX} test image`);
      if (s.pull_policy !== 'never') problems.push(`${svc}: pull_policy must be never`);
    }
    for (const p of s.ports ?? []) {
      if (p.host_ip !== '127.0.0.1') problems.push(`${svc}: port ${p.published} is published on ${p.host_ip || 'all interfaces'}`);
      names.push(`port ${p.published}`);
    }
    for (const v of s.volumes ?? []) {
      if (v.type === 'bind') {
        const norm = (x) => String(x).replace(/\\/g, '/').replace(/\/+$/, '').toLowerCase();
        if (!allowedBinds.some((b) => norm(v.source) === norm(b))) problems.push(`${svc}: unexpected bind mount ${v.source}`);
      } else if (v.type === 'volume' && cfg.volumes?.[v.source]?.name !== `${PREFIX}_${v.source}`) {
        problems.push(`${svc}: volume ${v.source} is not named ${PREFIX}_${v.source}`);
      }
    }
  }
  for (const [svc, s] of Object.entries(cfg.services ?? {})) {
    if (!(svc in wanted) && s.container_name && !s.container_name.startsWith(`${PREFIX}_`))
      problems.push(`${svc}: container_name ${s.container_name}`);
  }
  for (const [key, v] of Object.entries(cfg.volumes ?? {})) {
    if (!String(v.name).startsWith(`${PREFIX}_`)) problems.push(`volume ${key} is named ${v.name}`);
    names.push(`volume ${v.name}`);
  }
  for (const [key, n] of Object.entries(cfg.networks ?? {})) {
    if (!String(n.name).startsWith(`${PREFIX}_`)) problems.push(`network ${key} is named ${n.name}`);
    names.push(`network ${n.name}`);
  }
  if (problems.length) fail(`the merged compose config is not isolated:\n  - ${problems.join('\n  - ')}`);
  console.log(names.join('\n'));
}

function redact(envFile, extra) {
  const secrets = [...extra];
  for (const line of readFileSync(envFile, 'utf8').split(/\r?\n/)) {
    const m = /^([A-Za-z_][A-Za-z0-9_]*)=(.*)$/.exec(line);
    if (m && /PASSWORD|PASSWD|SECRET|TOKEN|KEY/.test(m[1])) secrets.push(m[2]);
  }
  const list = secrets.filter((s) => s.length >= 8).sort((a, b) => b.length - a.length);
  let text = readFileSync(0, 'utf8');
  for (const s of list) text = text.split(s).join('[hidden]');
  process.stdout.write(text);
}

function parseCidr(c) {
  const m = /^(\d+)\.(\d+)\.(\d+)\.(\d+)\/(\d+)$/.exec(c);
  if (!m) return null;
  const ip = ((+m[1] << 24) >>> 0) + (+m[2] << 16) + (+m[3] << 8) + +m[4];
  const size = 2 ** (32 - +m[5]);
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

/** One GET, verified against the run's own certificate (as host name localhost, which the certificate names). */
function status(url, caFile) {
  const req = https.get(url, { ca: readFileSync(caFile), servername: 'localhost', timeout: 5000 }, (res) => {
    res.resume();
    console.log(String(res.statusCode));
  });
  req.on('timeout', () => req.destroy(new Error('timeout')));
  req.on('error', () => console.log('000'));
}

switch (cmd) {
  case 'check-config': checkConfig(...args); break;
  case 'redact': redact(args[0], args.slice(1)); break;
  case 'overlaps': overlaps(args[0], args.slice(1)); break;
  case 'status': status(args[0], args[1]); break;
  default: fail(`unknown command ${cmd}`);
}
