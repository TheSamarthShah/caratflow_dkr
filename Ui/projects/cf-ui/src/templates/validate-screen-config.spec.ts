import { EntityDef } from '@cf/ui/core';
import { describe, expect, it } from 'vitest';
import { entityNamesOf, ScreenConfigContext, validateEntity, validateScreenConfig } from './validate-screen-config';

const item: EntityDef = {
  name: 'item',
  rowKey: 'id',
  rowVersion: 'rowVersion',
  fields: [
    { name: 'id', label: 'ID', type: 'number', key: 'auto' },
    { name: 'code', label: 'CODE', type: 'text', key: 'primary' },
    { name: 'name', label: 'NAME', type: 'text' },
    { name: 'isActive', label: 'ACTIVE', type: 'checkbox' },
    { name: 'rowVersion', label: 'VER', type: 'number', access: 'hidden' },
  ],
};
const filter: EntityDef = { name: 'itemFilter', rowKey: 'from', fields: [{ name: 'from', label: 'FROM', type: 'date' }] };

const ctx: ScreenConfigContext = {
  entities: { item, itemFilter: filter },
  hasDataSource: (n) => n === 'items',
  hasReportSource: (n) => n === 'itemHistory',
  hasCommand: (n) => n === 'item.archive',
};

const master = () => ({
  kind: 'master',
  id: 'item',
  title: 'ITEM_TITLE',
  entity: 'item',
  dataSource: 'items',
  list: { columns: [{ field: 'code' }, { field: 'name' }], defaultSort: [{ field: 'code', dir: 'asc' }],
    defaultFilters: { isActive: { op: 'eq', value: true } } },
  form: { sections: [{ fields: ['code', 'name', { name: 'isActive', newRow: true }] }] },
});

const report = () => ({
  kind: 'report',
  id: 'itemHistory',
  title: 'ITEM_HISTORY',
  filterEntity: 'itemFilter',
  filters: { sections: [{ fields: ['from'] }] },
  entity: 'item',
  columns: [{ field: 'code' }, { field: 'id', summary: 'count' }],
  dataSource: 'itemHistory',
});

describe('validateScreenConfig', () => {
  it('accepts a correct master and report', () => {
    expect(validateScreenConfig(master(), ctx)).toMatchObject({ ok: true, errors: [] });
    expect(validateScreenConfig(report(), ctx)).toMatchObject({ ok: true, errors: [] });
  });

  it('names every unknown field with its path (the "partyCod" typo)', () => {
    const cfg = master();
    cfg.list.columns.push({ field: 'nmae' });
    cfg.form.sections[0].fields.push('cod');
    cfg.list.defaultSort = [{ field: 'x', dir: 'up' }];
    const result = validateScreenConfig(cfg, ctx);
    expect(result.ok).toBe(false);
    expect(result.errors).toEqual(expect.arrayContaining([
      'list.columns[2].field: "nmae" is not a field of item',
      'form: "cod" is not a field of item',
      'list.defaultSort[0].field: "x" is not a field of item',
      'list.defaultSort[0].dir: "asc" or "desc"',
    ]));
  });

  it('reports unregistered entity / data source and an unknown kind', () => {
    expect(validateScreenConfig({ ...master(), entity: 'nope', dataSource: 'gone' }, ctx).errors).toEqual(expect.arrayContaining([
      'entity: entity "nope" is not registered (provideCfEntities)',
      'dataSource: "gone" is not registered (provideCfDataSources)',
    ]));
    expect(validateScreenConfig({ ...report(), dataSource: 'items' }, ctx).errors)
      .toContain('dataSource: "items" is not registered (provideCfReportSources)');
    expect(validateScreenConfig({ ...master(), kind: 'document' }, ctx).errors)
      .toContain('kind: must be "master" or "report", got "document"');
  });

  it('refuses unknown actions, and edit/copy on an addOnly screen', () => {
    const result = validateScreenConfig({ ...master(), addOnly: true, actions: ['new', 'edit', 'delete'] }, ctx);
    expect(result.errors).toEqual([
      'actions: "edit" is not allowed on an addOnly screen',
      'actions: unknown action "delete"',
    ]);
  });

  it('checks commands: registered handler, unique id that is not a built-in, known properties', () => {
    const ok = { id: 'archive', label: 'ARCHIVE', command: 'item.archive', shortcut: 'Alt+A' };
    expect(validateScreenConfig({ ...master(), commands: [ok] }, ctx).ok).toBe(true);

    const result = validateScreenConfig({
      ...master(),
      commands: [ok, { ...ok }, { id: 'save', label: 'X', command: 'nope' }, { id: 'x', label: '', command: 'item.archive', icon: 'y' }],
    }, ctx);
    expect(result.errors).toEqual([
      'commands[1].id: duplicate "archive"',
      'commands[2].id: "save" is a built-in action id',
      'commands[2].command: "nope" is not registered (provideCfMasterCommands)',
      'commands[3].label: required text key',
      'commands[3]: unknown property "icon"',
    ]);
  });

  it('refuses a field listed twice in a form and bad page sizes', () => {
    const cfg = { ...master(), form: { sections: [{ fields: ['code'] }, { fields: ['code'] }] } };
    (cfg.list as Record<string, unknown>)['pageSizes'] = [0, 25];
    expect(validateScreenConfig(cfg, ctx).errors).toEqual([
      'list.pageSizes: whole numbers from 1 to 500',
      'form: "code" appears twice',
    ]);
  });

  it('accepts only plain JSON: a function could never come from the database', () => {
    const cfg = { ...master(), extra: { onSave: () => 1 }, when: new Date() };
    expect(validateScreenConfig(cfg, ctx).errors).toEqual([
      'extra.onSave: only plain JSON values are allowed (found function)',
      'when: only plain JSON values are allowed (found object)',
    ]);
  });

  it('lists the entities a raw config needs', () => {
    expect(entityNamesOf(report())).toEqual(['item', 'itemFilter']);
    expect(entityNamesOf(null)).toEqual([]);
  });
});

describe('validateEntity', () => {
  it('accepts a good entity and reports structural problems', () => {
    expect(validateEntity(item, 'item')).toEqual([]);
    expect(validateEntity({ name: 'x', rowKey: 'id', rowVersion: 'v', fields: [{ name: 'a', label: 'A', type: 'text' },
      { name: 'a', label: 'A', type: 'text' }, { label: 'B' }] }, 'x')).toEqual([
      'entity x: duplicate field "a"',
      'entity x: fields[2].name required',
      'entity x: fields[2].type required',
      'entity x: rowKey must name one of its fields',
      'entity x: rowVersion must name one of its fields',
    ]);
  });
});
