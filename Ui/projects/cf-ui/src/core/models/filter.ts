/** One serializable query object for client and server mode alike (also AI-usable). */
export interface GridQuery {
  sort: { field: string; dir: 'asc' | 'desc' }[];
  filters: Record<string, ColumnFilter>;
  match: 'all' | 'any';
  page: { index: number; size: number } | null;
}
export interface ColumnFilter {
  op: 'contains' | 'startsWith' | 'endsWith' | 'eq' | 'ne' | 'gt' | 'lt' | 'between' | 'in' | 'empty';
  value?: unknown;
  value2?: unknown;
}
