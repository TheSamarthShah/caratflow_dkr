import { BaseColumn } from './common-column.model';

export type FormMode = 'Add' | 'Edit' | 'Copy' | 'Detail';

export interface FormColumn extends BaseColumn {
  isVisible: boolean;
  isReferenceScreen?: boolean;
  editableModes?: FormMode[];
  visibleModes?: FormMode[];

  // 2D Form Layout
  rowIndex?: number;
  columnGroupNumber?: number;
  colSpan?: number;
  fixedWidthPx?: number;

  onChangeCallback?: (value: unknown, formData: Record<string, unknown>) => void;
}