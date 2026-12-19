import {
  FormLayout,
  FormSection,
  GridColumnDef,
  MasterCommandConfig,
  MasterListConfig,
  MasterScreenConfig,
  ReportScreenConfig,
} from '@cf/ui/core';
import { describe, expect, it } from 'vitest';
import schema from '../../screen-config.schema.json';

/**
 * Keeps screen-config.schema.json (editor help) in step with the TypeScript types. Each sample is typed
 * `Required<...>`, so the COMPILER forces it to list every property of the type; the spec then compares
 * those names with the schema's. Adding a property on one side only fails here.
 */
const column: Required<GridColumnDef> = {
  field: 'a', width: 1, frozen: 'start', sortable: true, filterable: true, editable: false, summary: 'sum', summaryWeight: 'b',
};
const section: Required<FormSection> = { title: 't', span: 1, columns: 1, fields: ['a'] };
const layout: Required<FormLayout> = { columns: 1, sections: [section] };
const command: Required<MasterCommandConfig> = { id: 'c', label: 'C', command: 'h', shortcut: 'Alt+C' };
const list: Required<MasterListConfig> = { columns: [column], pageSizes: [10], defaultSort: [], defaultFilters: {} };
const master: Required<MasterScreenConfig> = {
  $schema: '', kind: 'master', id: 'x', title: 'X', entity: 'e', dataSource: 'd', list, form: layout,
  actions: ['new'], commands: [command], addOnly: false, draft: true,
};
const report: Required<ReportScreenConfig> = {
  $schema: '', kind: 'report', id: 'x', title: 'X', filterEntity: 'f', filters: layout, entity: 'e', columns: [column],
  dataSource: 'd', pageSizes: [10], autoRun: false,
};

const keys = (o: object) => Object.keys(o).sort();
const defs = schema.definitions;

describe('screen-config.schema.json', () => {
  it('has exactly the properties of the TypeScript types', () => {
    expect(keys(defs.master.properties)).toEqual(keys(master));
    expect(keys(defs.report.properties)).toEqual(keys(report));
    expect(keys(defs.masterList.properties)).toEqual(keys(list));
    expect(keys(defs.master.properties.commands.items.properties)).toEqual(keys(command));
    expect(keys(defs.gridColumn.properties)).toEqual(keys(column));
    expect(keys(defs.formLayout.properties)).toEqual(keys(layout));
    expect(keys(defs.formLayout.properties.sections.items.properties)).toEqual(keys(section));
  });
});
