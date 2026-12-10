import { FormColumn } from './form-column.model';

export type FilterCondition =
  | 'startsWith'
  | 'contains'
  | 'notContains'
  | 'endsWith'
  | 'equals'
  | 'notEquals'
  | 'lessThan'
  | 'greaterThan'
  | 'between'
  | 'dateIs'
  | 'dateIsNot'
  | 'dateIsBefore'
  | 'dateIsAfter';

export type MatchMode = 'all' | 'any';

export interface FilterFieldValue {
  condition: FilterCondition;
  from?: unknown;
  to?: unknown;
}

export interface FilterPayload {
  matchMode: MatchMode;
  criteria: Record<string, FilterFieldValue>;
}

export interface FilterColumn extends FormColumn {
  displayOrderForSearch?: number;
  searchRequired?: 'FROM' | 'TO' | 'BOTH' | 'ANY' | '';
  showMatchType?: boolean;
  filterConditions?: FilterCondition[];
  defaultFilterCondition?: FilterCondition;
}