import { BaseColumn } from './common-column.model';

export interface GridColumn extends BaseColumn {
  isVisibleInGrid: boolean;
  isVisibleInDetail?: boolean;
  isGridIgnore?: boolean;
  displayOrderForGrid?: number;
  isFrozen?: boolean;
  isSortable?: boolean;
  isFilterable?: boolean; // Quick-filter bar inside the grid header
  widthPx?: number;
  tabIndex?: number;
  tabGroup?: {
    tabCaption: string;
    colSpan: number;
  };
  childColumns?: GridColumn[];
  onChangeCallback?: (rowData: Record<string, unknown>) => void;
}

export interface GridConfig {
  gridId: string;
  columns: GridColumn[];
  selectionMode?: 'none' | 'single' | 'multiple';
  showPaginator?: boolean;
  pageSizes?: number[];
  showExport?: boolean;
  showSortData?: boolean;
  isEditableGrid?: boolean;
  resizableCols?: boolean;
  stickyHeader?: boolean;
  addTotalRow?: boolean;
  primaryKeyField?: string;
}