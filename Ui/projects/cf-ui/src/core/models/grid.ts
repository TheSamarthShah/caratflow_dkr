import { EntityDef } from './field';

/** Grid definition (docs/cf-ui-design.md §3). Columns reference entity fields by name. */
export interface GridDef {
  entity: EntityDef;
  columns: GridColumnDef[];
  editable?: boolean;
  allowAdd?: boolean;            // default true when editable
  allowDelete?: boolean;         // default true when editable
  selection?: 'none' | 'single' | 'multiple';
  data?: 'client' | 'server';    // server: sort/filter/page sent as GridQuery
  paging?: { sizes: number[] } | false;
  rowActions?: string[];         // ScreenAction ids shown per row (view/edit/delete…)
  showRowNumbers?: boolean;
  totals?: boolean;              // sticky summary footer
}
export interface GridColumnDef {
  field: string;
  width?: number;
  frozen?: 'start' | 'end';
  sortable?: boolean;
  filterable?: boolean;
  editable?: boolean;            // opt-in per column
  summary?: 'sum' | 'avg' | 'weightedAvg' | 'min' | 'max' | 'count';
  summaryWeight?: string;        // weightedAvg: Σ(v × w) / Σw, e.g. a ratio weighted by quantity
}
