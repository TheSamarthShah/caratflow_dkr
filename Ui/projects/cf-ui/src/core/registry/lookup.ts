import { EnvironmentProviders, InjectionToken, makeEnvironmentProviders, Type } from '@angular/core';
import { FieldType } from '../models/field';

/**
 * Library ↔ app contract for lookups (docs/cf-ui-design.md §6b). The library knows no URLs:
 * the app implements this once (CaratFlow: one `POST /api/lookup/{id}` backed by a server registry).
 *
 * This is the ONE deliberate exception to "components never touch APIs": cf-lookup searches
 * through it by itself. It only ever SEARCHES, it never saves.
 */
export interface CfLookupQuery {
  text: string;
  /** true: match `codeField` exactly (Enter fast path: party code, phone, tag no, barcode). */
  exact?: boolean;
  params: Record<string, unknown>;
  page: { index: number; size: number };
}

export interface LookupColumn {
  field: string;
  /** Text code → CF_TEXT_RESOLVER. */
  label: string;
  type?: FieldType;
  width?: number;
}

export interface CfLookupResult {
  rows: Record<string, unknown>[];
  total: number;
  /** Columns for the full lookup dialog. */
  columns: LookupColumn[];
}

export interface CfLookupSource {
  search(id: string, query: CfLookupQuery): Promise<CfLookupResult>;
  /** Batch: rows for stored values (Edit/Detail load, grids). One call for all rows, never N calls. */
  resolve(id: string, values: unknown[], params?: Record<string, unknown>): Promise<Record<string, unknown>[]>;
}

/** No default: a lookup field without a registered source is a wiring bug, reported by cf-lookup. */
export const CF_LOOKUP_SOURCE = new InjectionToken<CfLookupSource>('CF_LOOKUP_SOURCE');

/**
 * Registers the app's lookup source: a class (it may inject HttpClient) or a factory.
 *   provideCfLookupSource(AppLookupSource)
 */
export function provideCfLookupSource(source: Type<CfLookupSource> | (() => CfLookupSource)): EnvironmentProviders {
  // A class has a prototype with methods; an arrow factory has no prototype.
  const isClass = typeof source === 'function' && source.prototype !== undefined;
  return makeEnvironmentProviders([
    isClass
      ? { provide: CF_LOOKUP_SOURCE, useClass: source as Type<CfLookupSource> }
      : { provide: CF_LOOKUP_SOURCE, useFactory: source as () => CfLookupSource },
  ]);
}
