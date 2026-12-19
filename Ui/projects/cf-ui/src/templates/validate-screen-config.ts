import {
  ADD_ONLY_ACTION_IDS,
  EntityDef,
  FormLayout,
  GridColumnDef,
  layoutFieldNames,
  MASTER_ACTION_IDS,
  MasterScreenConfig,
  ReportScreenConfig,
  ScreenConfig,
} from '@cf/ui/core';

/**
 * Runtime check of a screen config (D12). Configs are JSON (files today, the database later), so the
 * compiler never sees them: a typo such as "partyCod" must fail here, with a readable message, instead
 * of rendering a broken screen. The screen host runs it on every load; a spec runs it over every file.
 *
 * Pure: the caller resolves the entities first and passes what the registries know.
 */
export interface ScreenConfigContext {
  /** Entities named by the config, already loaded (missing = not registered). */
  entities: Readonly<Record<string, EntityDef | undefined>>;
  hasDataSource(name: string): boolean;
  hasReportSource(name: string): boolean;
  /** Is a master command handler registered under this name (provideCfMasterCommands)? */
  hasCommand(name: string): boolean;
}

/** Ids the master template uses for its own actions: a command must not take one of them. */
const RESERVED_ACTION_IDS: readonly string[] = [...MASTER_ACTION_IDS, 'nextPart', 'prevPart', 'part1', 'part2'];

export type ScreenConfigResult =
  | { ok: true; config: ScreenConfig; errors: [] }
  | { ok: false; errors: string[] };

/** Entity names a raw config refers to, so the caller knows what to load before validating. */
export function entityNamesOf(raw: unknown): string[] {
  if (!isObject(raw)) return [];
  return [raw['entity'], raw['filterEntity']].filter((n): n is string => typeof n === 'string');
}

export function validateScreenConfig(raw: unknown, ctx: ScreenConfigContext): ScreenConfigResult {
  const errors: string[] = [];
  const err = (msg: string) => errors.push(msg);

  if (!isObject(raw)) return { ok: false, errors: ['config must be an object'] };
  checkPlainJson(raw, '', err);
  if (!isNonEmptyString(raw['id'])) err('id: required text');
  if (!isNonEmptyString(raw['title'])) err('title: required text key');

  if (raw['kind'] === 'master') validateMaster(raw, ctx, err);
  else if (raw['kind'] === 'report') validateReport(raw, ctx, err);
  else err(`kind: must be "master" or "report", got ${JSON.stringify(raw['kind'])}`);

  return errors.length ? { ok: false, errors } : { ok: true, config: raw as unknown as ScreenConfig, errors: [] };
}

/** Light structural check of an entity loaded from JSON. */
export function validateEntity(raw: unknown, name: string): string[] {
  const errors: string[] = [];
  if (!isObject(raw)) return [`entity ${name}: must be an object`];
  checkPlainJson(raw, `entity ${name}`, (m) => errors.push(m));
  const fields = raw['fields'];
  if (!Array.isArray(fields) || fields.length === 0) return [...errors, `entity ${name}: fields must be a non-empty array`];
  const names = new Set<string>();
  fields.forEach((f, i) => {
    if (!isObject(f) || !isNonEmptyString(f['name'])) errors.push(`entity ${name}: fields[${i}].name required`);
    else if (names.has(f['name'] as string)) errors.push(`entity ${name}: duplicate field "${f['name']}"`);
    else names.add(f['name'] as string);
    if (isObject(f) && !isNonEmptyString(f['label'])) errors.push(`entity ${name}: fields[${i}].label required`);
    if (isObject(f) && !isNonEmptyString(f['type'])) errors.push(`entity ${name}: fields[${i}].type required`);
  });
  if (!isNonEmptyString(raw['rowKey']) || !names.has(raw['rowKey'] as string)) {
    errors.push(`entity ${name}: rowKey must name one of its fields`);
  }
  if (raw['rowVersion'] !== undefined && !names.has(raw['rowVersion'] as string)) {
    errors.push(`entity ${name}: rowVersion must name one of its fields`);
  }
  return errors;
}

// ------------------------------------------------------------------ master

function validateMaster(raw: Record<string, unknown>, ctx: ScreenConfigContext, err: (m: string) => void): void {
  const cfg = raw as Partial<MasterScreenConfig>;
  const entity = requireEntity(cfg.entity, 'entity', ctx, err);
  if (!isNonEmptyString(cfg.dataSource)) err('dataSource: required');
  else if (!ctx.hasDataSource(cfg.dataSource)) err(`dataSource: "${cfg.dataSource}" is not registered (provideCfDataSources)`);

  if (!isObject(cfg.list)) err('list: required');
  else {
    checkColumns(cfg.list.columns, entity, 'list.columns', err);
    checkPageSizes(cfg.list.pageSizes, 'list.pageSizes', err);
    for (const [i, s] of (Array.isArray(cfg.list.defaultSort) ? cfg.list.defaultSort : []).entries()) {
      checkField(entity, s?.field, `list.defaultSort[${i}].field`, err);
      if (s?.dir !== 'asc' && s?.dir !== 'desc') err(`list.defaultSort[${i}].dir: "asc" or "desc"`);
    }
    for (const field of Object.keys(isObject(cfg.list.defaultFilters) ? cfg.list.defaultFilters : {})) {
      checkField(entity, field, `list.defaultFilters.${field}`, err);
    }
  }
  checkLayout(cfg.form, entity, 'form', err);

  if (cfg.actions !== undefined) {
    if (!Array.isArray(cfg.actions)) err('actions: must be an array');
    else {
      const allowed = cfg.addOnly ? ADD_ONLY_ACTION_IDS : MASTER_ACTION_IDS;
      for (const a of cfg.actions) {
        if (!(MASTER_ACTION_IDS as readonly unknown[]).includes(a)) err(`actions: unknown action "${String(a)}"`);
        else if (!(allowed as readonly unknown[]).includes(a)) err(`actions: "${a}" is not allowed on an addOnly screen`);
      }
    }
  }
  checkCommands(cfg.commands, ctx, err);
  if (cfg.addOnly !== undefined && typeof cfg.addOnly !== 'boolean') err('addOnly: must be true or false');
  if (cfg.draft !== undefined && typeof cfg.draft !== 'boolean') err('draft: must be true or false');
}

function checkCommands(commands: unknown, ctx: ScreenConfigContext, err: (m: string) => void): void {
  if (commands === undefined) return;
  if (!Array.isArray(commands)) {
    err('commands: must be an array');
    return;
  }
  const ids = new Set<string>();
  commands.forEach((c: unknown, i) => {
    const path = `commands[${i}]`;
    if (!isObject(c)) {
      err(`${path}: must be an object`);
      return;
    }
    const id = c['id'];
    if (!isNonEmptyString(id)) err(`${path}.id: required`);
    else if (RESERVED_ACTION_IDS.includes(id)) err(`${path}.id: "${id}" is a built-in action id`);
    else if (ids.has(id)) err(`${path}.id: duplicate "${id}"`);
    else ids.add(id);
    if (!isNonEmptyString(c['label'])) err(`${path}.label: required text key`);
    if (!isNonEmptyString(c['command'])) err(`${path}.command: required`);
    else if (!ctx.hasCommand(c['command'])) err(`${path}.command: "${c['command']}" is not registered (provideCfMasterCommands)`);
    if (c['shortcut'] !== undefined && !isNonEmptyString(c['shortcut'])) err(`${path}.shortcut: must be text such as "Alt+R"`);
    for (const key of Object.keys(c)) {
      if (!['id', 'label', 'command', 'shortcut'].includes(key)) err(`${path}: unknown property "${key}"`);
    }
  });
}

// ------------------------------------------------------------------ report

function validateReport(raw: Record<string, unknown>, ctx: ScreenConfigContext, err: (m: string) => void): void {
  const cfg = raw as Partial<ReportScreenConfig>;
  const filterEntity = requireEntity(cfg.filterEntity, 'filterEntity', ctx, err);
  const entity = requireEntity(cfg.entity, 'entity', ctx, err);
  if (!isNonEmptyString(cfg.dataSource)) err('dataSource: required');
  else if (!ctx.hasReportSource(cfg.dataSource)) err(`dataSource: "${cfg.dataSource}" is not registered (provideCfReportSources)`);
  checkLayout(cfg.filters, filterEntity, 'filters', err);
  checkColumns(cfg.columns, entity, 'columns', err);
  checkPageSizes(cfg.pageSizes, 'pageSizes', err);
  if (cfg.autoRun !== undefined && typeof cfg.autoRun !== 'boolean') err('autoRun: must be true or false');
}

// ------------------------------------------------------------------ shared checks

function requireEntity(name: unknown, path: string, ctx: ScreenConfigContext, err: (m: string) => void): EntityDef | null {
  if (!isNonEmptyString(name)) {
    err(`${path}: required`);
    return null;
  }
  const entity = ctx.entities[name];
  if (!entity) err(`${path}: entity "${name}" is not registered (provideCfEntities)`);
  return entity ?? null;
}

function checkField(entity: EntityDef | null, field: unknown, path: string, err: (m: string) => void): void {
  if (!isNonEmptyString(field)) err(`${path}: field name required`);
  // Without the entity there is nothing to compare against; requireEntity already reported it.
  else if (entity && !entity.fields.some((f) => f.name === field)) err(`${path}: "${field}" is not a field of ${entity.name}`);
}

function checkColumns(columns: GridColumnDef[] | undefined, entity: EntityDef | null, path: string, err: (m: string) => void): void {
  if (!Array.isArray(columns) || columns.length === 0) {
    err(`${path}: must be a non-empty array`);
    return;
  }
  columns.forEach((c, i) => checkField(entity, c?.field, `${path}[${i}].field`, err));
}

function checkLayout(layout: FormLayout | undefined, entity: EntityDef | null, path: string, err: (m: string) => void): void {
  if (!isObject(layout) || !Array.isArray(layout.sections) || layout.sections.length === 0) {
    err(`${path}.sections: must be a non-empty array`);
    return;
  }
  layout.sections.forEach((s, i) => {
    if (!Array.isArray(s?.fields)) err(`${path}.sections[${i}].fields: must be an array`);
  });
  const names = layoutFieldNames({ sections: layout.sections.filter((s) => Array.isArray(s?.fields)) });
  const seen = new Set<string>();
  names.forEach((name) => {
    checkField(entity, name, `${path}`, err);
    if (seen.has(name)) err(`${path}: "${name}" appears twice`);
    seen.add(name);
  });
}

function checkPageSizes(sizes: unknown, path: string, err: (m: string) => void): void {
  if (sizes === undefined) return;
  if (!Array.isArray(sizes) || sizes.length === 0 || !sizes.every((n) => Number.isInteger(n) && n > 0 && n <= 500)) {
    err(`${path}: whole numbers from 1 to 500`);
  }
}

/** JSON-safe only: anything else (a function, a Date, a class instance) could never come from the database. */
function checkPlainJson(value: unknown, path: string, err: (m: string) => void): void {
  if (value === null || ['string', 'number', 'boolean'].includes(typeof value)) {
    if (typeof value === 'number' && !Number.isFinite(value)) err(`${path || '(root)'}: not a finite number`);
    return;
  }
  if (Array.isArray(value)) {
    value.forEach((v, i) => checkPlainJson(v, `${path}[${i}]`, err));
    return;
  }
  if (isObject(value) && Object.getPrototypeOf(value) === Object.prototype) {
    for (const [k, v] of Object.entries(value)) checkPlainJson(v, path ? `${path}.${k}` : k, err);
    return;
  }
  err(`${path || '(root)'}: only plain JSON values are allowed (found ${typeof value})`);
}

function isObject(v: unknown): v is Record<string, unknown> {
  return typeof v === 'object' && v !== null && !Array.isArray(v);
}

function isNonEmptyString(v: unknown): v is string {
  return typeof v === 'string' && v.trim() !== '';
}
