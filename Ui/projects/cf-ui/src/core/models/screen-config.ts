import { GridColumnDef } from './grid';
import { GridQuery } from './filter';
import { FormLayout } from './layout';

/**
 * JSON screen configs for the master and report templates (docs/cf-ui-design.md §6 Templates, D12).
 *
 * Plain data only: no functions, no class instances. They live in `.json` files today and will come
 * from the database later, so nothing here may depend on TypeScript checking them: `validateScreenConfig`
 * (@cf/ui/templates) checks them at runtime, and `screen-config.schema.json` helps while editing.
 * Entities, data sources and report sources are referenced BY NAME and looked up in registries.
 */

/** Built-in master actions. There is no delete: masters are deactivated through an `isActive` field. */
export type MasterActionId = 'new' | 'edit' | 'copy' | 'save' | 'saveNew' | 'cancel';

export const MASTER_ACTION_IDS: readonly MasterActionId[] = ['new', 'edit', 'copy', 'save', 'saveNew', 'cancel'];
/** Actions that make sense when saved rows can't change (D12: daily rates). */
export const ADD_ONLY_ACTION_IDS: readonly MasterActionId[] = ['new', 'save', 'saveNew', 'cancel'];

export interface MasterListConfig {
  columns: GridColumnDef[];
  /** First size is the default page size. Default [25, 50, 100]. */
  pageSizes?: number[];
  defaultSort?: GridQuery['sort'];
  /** Filters applied when the screen opens, e.g. `{ "isActive": { "op": "eq", "value": true } }`. */
  defaultFilters?: GridQuery['filters'];
}

export interface MasterScreenConfig {
  /** Editors use it for autocomplete; ignored at runtime. */
  $schema?: string;
  kind: 'master';
  /** Unique screen id; also part of the draft key. */
  id: string;
  /** Text key. */
  title: string;
  /** Entity name in provideCfEntities. */
  entity: string;
  /** Name in provideCfDataSources (a CfDataSource). */
  dataSource: string;
  list: MasterListConfig;
  form: FormLayout;
  /** Default: every action that applies (ADD_ONLY_ACTION_IDS when addOnly). */
  actions?: MasterActionId[];
  /** Saved rows can't change: they open in Detail, and Edit/Copy are not offered. */
  addOnly?: boolean;
  /** Keep unsaved edits as a browser draft. Default true. */
  draft?: boolean;
}

export interface ReportScreenConfig {
  $schema?: string;
  kind: 'report';
  id: string;
  title: string;
  /** Entity of the filter form (mode Add, so `defaults.add` gives the initial filters). */
  filterEntity: string;
  filters: FormLayout;
  /** Entity of the result rows. */
  entity: string;
  columns: GridColumnDef[];
  /** Name in provideCfReportSources (a CfReportSource). */
  dataSource: string;
  /** Default [50, 100, 200]. */
  pageSizes?: number[];
  /** Run once on open with the default filters. */
  autoRun?: boolean;
}

export type ScreenConfig = MasterScreenConfig | ReportScreenConfig;
