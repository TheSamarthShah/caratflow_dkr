export type EditorType =
  | 'text'
  | 'number'
  | 'date'
  | 'datetime'
  | 'select'
  | 'checkbox'
  | 'radio'
  | 'checkbox-group'
  | 'textarea';

export type CopyUsageValue =
  | 'defaultCopyValue'
  | 'defaultAddValue'
  | 'copiedDataValue';

export type ColumnAlignment = 'left' | 'center' | 'right';

export interface SelectOption {
  code: string | number | boolean;
  caption: string;
}

export interface RefScreenRelation {
  sourceField: string;
  targetField: string;
}

export interface DependentOperations {
  calculations?: Array<{
    dependentField: string;
    operant: '+' | '-' | '*' | '/';
    targetField: string;
  }>;
  childOperations?: Array<{
    actionName: 'enable' | 'disable' | 'show' | 'hide' | 'require';
    compareValue: unknown;
    targetField: string;
  }>;
}

export interface ChildAggregation {
  operation: 'sum' | 'avg' | 'count' | 'min' | 'max';
  sourceGrid: string;
  sourceField: string;
}

export interface BaseColumn {
  dataField: string;
  caption: string; // Message code or display text
  editorType: EditorType;

  // Optional DB metadata (when driven by backend metadata)
  tableName?: string;
  dbColName?: string;

  // State & Identity
  isPrimaryKey?: boolean;
  isAutoGenerate?: boolean;
  isEditable?: boolean;
  isReadonly?: boolean;
  isDisabled?: boolean;
  isRequired?: boolean;
  placeholder?: string;

  // Validation & Formatting
  maxLength?: number;
  minValue?: number;
  maxValue?: number;
  dataPrecision?: number;
  dataScale?: number;
  dateFormat?: string;
  alignment?: ColumnAlignment;
  isSpinButton?: boolean;

  // Options & Reference Lookup
  memberList?: SelectOption[];
  referenceScreenId?: string;
  refRelations?: RefScreenRelation[];

  // Defaults
  defaultAddValue?: unknown;
  defaultCopyValue?: unknown;
  useValueWhenCopy?: CopyUsageValue;

  // Dynamic Calculations & Aggregations
  calculationFormula?: string;
  dependentOperations?: DependentOperations;
  childAggregation?: ChildAggregation;
}