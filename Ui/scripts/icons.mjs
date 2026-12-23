// Material Symbols subset: only the icons CaratFlow uses, instead of the 4 MB full font.
//
//   npm run icons          collect the icon names, write src/icons/ (font, CSS, LICENSE, icons.json). Commit the result.
//   node scripts/icons.mjs --check
//                          fail when a name used in the code is not in the committed subset (part of `npm test`).
//
// A missing icon is not an error the browser reports: <mat-icon> just shows its NAME as text. Hence the check.
//
// How the subset is made: the font draws an icon through a ligature ("visibility" → one glyph). HarfBuzz keeps a
// ligature only when its letters AND the icon glyph are kept. Subsetting by the names' letters alone pulls in nearly
// every ligature (3.6 MB), because "layout closure" keeps everything those letters can form. So the text is the
// letters plus each icon's OWN codepoint (from the font's cmap), with noLayoutClosure: about 30 kB.
// The FILL, wght and opsz axes stay variable (_icon.scss uses them); GRAD is pinned to 0 (nothing uses it).

import * as fontkit from 'fontkit';
import { readdirSync, readFileSync, statSync, writeFileSync, mkdirSync } from 'node:fs';
import { dirname, join, relative, sep } from 'node:path';
import { fileURLToPath } from 'node:url';
import subsetFont from 'subset-font';

const UI = join(dirname(fileURLToPath(import.meta.url)), '..');
const SOURCE_DIR = join(UI, 'node_modules', 'material-symbols');
const SOURCE_FONT = join(SOURCE_DIR, 'material-symbols-outlined.woff2');
const OUT_DIR = join(UI, 'src', 'icons');
const OUT_FONT = join(OUT_DIR, 'material-symbols-outlined.woff2');
const OUT_LIST = join(OUT_DIR, 'icons.json');
const MAX_BYTES = 100 * 1024;
const SCAN = ['src', join('projects', 'cf-ui', 'src')];
const NAME = /^[a-z0-9_]+$/;

/**
 * Icon names that templates build in code, per template and expression. The script checks that every name listed
 * here appears as a string literal in `source`, so the list cannot silently drift from the code.
 * `fromIconProps`: the names are `icon: '…'` values (menu items, nav rail), collected from every TS/JSON file.
 */
const KNOWN = {
  'projects/cf-ui/src/grid/cf-grid.html|c.sortIcon': {
    source: 'projects/cf-ui/src/grid/cf-grid.ts', names: ['arrow_upward', 'arrow_downward'],
  },
  'projects/cf-ui/src/grid/cf-grid.html|actionIcon(action)': {
    source: 'projects/cf-ui/src/grid/cf-grid.ts', names: ['delete', 'edit', 'content_copy', 'open_in_new', 'arrow_forward'],
  },
  'projects/cf-ui/src/editors/confirm-chip/confirm-chip.html|icon[s]': {
    source: 'projects/cf-ui/src/editors/confirm-chip/confirm-chip.ts', names: ['auto_awesome', 'scale', 'barcode_scanner'],
  },
  // cf-banner: the `icon` input (every icon="…" attribute is collected) or its default.
  'projects/cf-ui/src/feedback/banner/banner.html|iconName()': {
    source: 'projects/cf-ui/src/feedback/banner/banner.ts', names: ['error', 'info'],
  },
  'src/app/features/home/home.html|item.icon': { fromIconProps: true },
  'src/app/layout/app-menu-panel/app-menu-panel.html|item.icon': { fromIconProps: true },
  'projects/cf-ui/src/shell/app-shell/app-shell.html|item.icon': { fromIconProps: true },
};

// ------------------------------------------------------------------------------------------------ collect

function* files(dir) {
  for (const entry of readdirSync(dir, { withFileTypes: true })) {
    const path = join(dir, entry.name);
    if (entry.isDirectory()) {
      if (entry.name !== 'icons') yield* files(path);
    } else if (/\.(html|ts|json)$/.test(entry.name) && !entry.name.endsWith('.spec.ts')) yield path;
  }
}

const literals = (expr) => [...expr.matchAll(/'([^']*)'|"([^"]*)"/g)].map((m) => m[1] ?? m[2]);

/** One `{{ expr }}` inside <mat-icon>: a literal, a ternary of two literals, or a KNOWN expression. */
function fromExpression(file, expr, problems) {
  const known = KNOWN[`${file}|${expr}`];
  if (known) return known.fromIconProps ? [] : known.names;
  if (/^'[a-z0-9_]+'$/.test(expr)) return literals(expr);
  if (/^[\w$.()!&|\s]+\?\s*'[a-z0-9_]+'\s*:\s*'[a-z0-9_]+'$/.test(expr)) return literals(expr);
  problems.push(`${file}: <mat-icon>{{ ${expr} }}</mat-icon> builds a name the collector does not know. ` +
    `Use literals, or add it to KNOWN in scripts/icons.mjs with the names it can produce.`);
  return [];
}

export function collect() {
  const names = new Map(); // name → first place it was seen
  const problems = [];
  const add = (name, where) => {
    if (!NAME.test(name)) problems.push(`${where}: "${name}" is not an icon name`);
    else if (!names.has(name)) names.set(name, where);
  };

  for (const root of SCAN) {
    for (const path of files(join(UI, root))) {
      const file = relative(UI, path).split(sep).join('/');
      const text = readFileSync(path, 'utf8');

      // <mat-icon …>content</mat-icon>, also over several lines and in inline templates.
      for (const m of text.matchAll(/<mat-icon\b[^>]*>([\s\S]*?)<\/mat-icon>/g)) {
        const content = m[1].trim();
        const expr = /^\{\{([\s\S]*)\}\}$/.exec(content);
        if (expr) for (const name of fromExpression(file, expr[1].trim(), problems)) add(name, file);
        else if (content) add(content, file);
      }
      if (text.includes('<mat-icon') && /svgIcon/.test(text)) problems.push(`${file}: svgIcon is not covered by the font subset`);

      // icon="name" (cf-banner); [icon]="…" only with literals.
      for (const m of text.matchAll(/\sicon="([^"]*)"/g)) add(m[1], file);
      for (const m of text.matchAll(/\[icon\]="([^"]*)"/g)) {
        const found = literals(m[1]);
        if (!found.length) problems.push(`${file}: [icon]="${m[1]}" has no literal names`);
        for (const name of found) add(name, file);
      }

      // icon: 'name' in TS (menu items, nav rail), "icon": "name" in JSON screen configs.
      if (file.endsWith('.ts')) {
        for (const m of text.matchAll(/\bicon\s*:\s*(['"])([^'"]*)\1/g)) add(m[2], file);
        for (const m of text.matchAll(/\bicon\??\s*:\s*([A-Za-z_$][\w$.]*)\s*[,}\n]/g)) {
          if (!/^(string|null|undefined)$/.test(m[1])) problems.push(`${file}: icon: ${m[1]} is not a literal name`);
        }
      } else if (file.endsWith('.json')) {
        for (const m of text.matchAll(/"icon"\s*:\s*"([^"]*)"/g)) add(m[1], file);
      }
    }
  }

  // The KNOWN lists must match their code.
  for (const [key, known] of Object.entries(KNOWN)) {
    if (known.fromIconProps) continue;
    const source = readFileSync(join(UI, known.source), 'utf8');
    for (const name of known.names) {
      if (!source.includes(`'${name}'`)) problems.push(`KNOWN ${key}: '${name}' does not appear in ${known.source}`);
    }
  }
  return { names: [...names.keys()].sort(), problems };
}

// ------------------------------------------------------------------------------------------------ font

const openFont = (path) => fontkit.create(readFileSync(path));

/** Glyph id → codepoint, from the cmap (an icon glyph also has its own private-use codepoint, ≥ U+E000). */
function codepointsByGlyph(font) {
  const map = new Map();
  for (const cp of font.characterSet) {
    const id = font.glyphForCodePoint(cp).id;
    if (!map.has(id) || cp >= 0xe000) map.set(id, cp);
  }
  return map;
}

/** The single glyph the name's ligature forms, or null (no ligature: the name would show as text). */
function iconGlyph(font, name) {
  const glyphs = font.layout(name).glyphs;
  return glyphs.length === 1 && glyphs[0].id !== 0 ? glyphs[0] : null;
}

function missingIn(fontPath, names) {
  const font = openFont(fontPath);
  return names.filter((name) => !iconGlyph(font, name));
}

// ------------------------------------------------------------------------------------------------ commands

function fail(lines) {
  console.error(lines.join('\n'));
  process.exit(1);
}

async function generate() {
  const { names, problems } = collect();
  if (problems.length) fail(problems);

  const font = openFont(SOURCE_FONT);
  const byGlyph = codepointsByGlyph(font);
  const codepoints = {};
  const noCodepoint = [];
  for (const name of names) {
    const glyph = iconGlyph(font, name);
    const cp = glyph && byGlyph.get(glyph.id);
    if (cp === undefined || cp === null) noCodepoint.push(name);
    else codepoints[name] = cp;
  }
  if (noCodepoint.length) fail([`No icon (or no codepoint) in Material Symbols for: ${noCodepoint.join(', ')}`]);

  const letters = [...new Set(names.join(''))].join('');
  const text = letters + Object.values(codepoints).map((cp) => String.fromCodePoint(cp)).join('');
  const subset = await subsetFont(readFileSync(SOURCE_FONT), text, {
    targetFormat: 'woff2',
    noLayoutClosure: true,
    variationAxes: { GRAD: 0 },
  });
  if (subset.length > MAX_BYTES) fail([`Subset is ${(subset.length / 1024).toFixed(1)} kB, over the ${MAX_BYTES / 1024} kB limit.`]);

  mkdirSync(OUT_DIR, { recursive: true });
  writeFileSync(OUT_FONT, subset);
  writeFileSync(join(OUT_DIR, 'material-symbols-outlined.css'), css());
  writeFileSync(join(OUT_DIR, 'LICENSE'), readFileSync(join(SOURCE_DIR, 'LICENSE')));
  const version = JSON.parse(readFileSync(join(SOURCE_DIR, 'package.json'), 'utf8')).version;
  const list = Object.fromEntries(names.map((n) => [n, codepoints[n].toString(16)]));
  writeFileSync(OUT_LIST, JSON.stringify({ source: `material-symbols@${version}`, icons: list }, null, 2) + '\n');

  const missing = missingIn(OUT_FONT, names);
  if (missing.length) fail([`The subset does not draw: ${missing.join(', ')}`]);
  console.log(`${names.length} icons, ${(subset.length / 1024).toFixed(1)} kB → ${relative(UI, OUT_DIR)}`);
}

function check() {
  const { names, problems } = collect();
  if (statSync(OUT_FONT).size > MAX_BYTES) problems.push(`${relative(UI, OUT_FONT)} is over ${MAX_BYTES / 1024} kB`);
  const missing = missingIn(OUT_FONT, names);
  if (missing.length) {
    problems.push(`Not in the icon subset (they would show as text): ${missing.join(', ')}. Run: npm run icons`);
  }
  if (problems.length) fail(problems);
  console.log(`icons: all ${names.length} names are in the subset`);
}

/** The class rules of material-symbols/outlined.css, pointing at the subset. */
function css() {
  return `/* Generated by scripts/icons.mjs (npm run icons): a subset of material-symbols/outlined.css. Do not edit. */
@font-face {
  font-family: "Material Symbols Outlined";
  font-style: normal;
  font-weight: 100 700;
  font-display: block;
  src: url("./material-symbols-outlined.woff2") format("woff2");
}
.material-symbols-outlined {
  font-family: "Material Symbols Outlined";
  font-weight: normal;
  font-style: normal;
  font-size: 24px;
  line-height: 1;
  letter-spacing: normal;
  text-transform: none;
  display: inline-block;
  white-space: nowrap;
  word-wrap: normal;
  direction: ltr;
  -webkit-font-smoothing: antialiased;
  -moz-osx-font-smoothing: grayscale;
  text-rendering: optimizeLegibility;
  font-feature-settings: "liga";
}
`;
}

if (process.argv.includes('--check')) check();
else await generate();
