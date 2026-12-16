import {
  EnvironmentProviders,
  inject,
  Injectable,
  InjectionToken,
  Injector,
  makeEnvironmentProviders,
  Type,
} from '@angular/core';
import { CfDataSource, EntityDef, FieldMessage, GridQuery } from '@cf/ui/core';
import type { GridTotals } from '@cf/ui/grid';

/**
 * Registries of the JSON templates (docs/cf-ui-design.md §6 Templates, D12). A screen config only
 * NAMES its entity, data source and report source; the app registers what each name means.
 *
 * cf-form and cf-grid never see these: only the templates (the containers) read them. That keeps
 * "components never call APIs" (§0.7) while one cf-master-screen works for every master.
 */

type Row = Record<string, unknown>;

/** What a report template asks the app for. One call per run or page change. */
export interface CfReportSource {
  run(filters: Readonly<Row>, query: GridQuery): Promise<CfReportResult | CfReportRejected>;
}

/**
 * The server refused the filters (e.g. a 422 "date range too long"). Like a failed SaveOutcome: INLINE
 * messages with a field go under that filter field, the rest to the error summary. Throw only for
 * real failures (offline, 500): those show the generic CF_LOAD_FAILED.
 */
export interface CfReportRejected {
  ok: false;
  messages: readonly FieldMessage[];
}
export interface CfReportResult {
  ok?: true;
  rows: Row[];
  total: number;
  /** Server totals for the grid footer: field → decimal string / number / null (computed over ALL matching rows). */
  totals?: GridTotals;
}

/**
 * A loader returns the JSON (or the module that wraps it): `() => import('./party.screen.json')`.
 * A dynamic import keeps each screen in its own lazy chunk; later the loader can call the API instead.
 */
export type CfJsonLoader = () => unknown;

type Entries<V> = Readonly<Record<string, V>>;

export const CF_ENTITIES = new InjectionToken<Entries<CfJsonLoader>[]>('CF_ENTITIES');
export const CF_SCREENS = new InjectionToken<Entries<CfJsonLoader>[]>('CF_SCREENS');
export const CF_DATA_SOURCES = new InjectionToken<Entries<Type<CfDataSource<Row>>>[]>('CF_DATA_SOURCES');
export const CF_REPORT_SOURCES = new InjectionToken<Entries<Type<CfReportSource>>[]>('CF_REPORT_SOURCES');

/**
 * Who is working at this browser, for draft keys: e.g. `${clientCode}:${userId}`. A function, because
 * it changes at login. null = nobody known → drafts are OFF (never one shared bucket on a counter PC).
 */
export const CF_DRAFT_SCOPE = new InjectionToken<() => string | null>('CF_DRAFT_SCOPE', {
  providedIn: 'root',
  factory: () => () => null,
});

function provideEntries<V>(token: InjectionToken<Entries<V>[]>, entries: Entries<V>): EnvironmentProviders {
  return makeEnvironmentProviders([{ provide: token, multi: true, useValue: entries }]);
}

/** Entity JSON by name: `{ party: () => import('./party.entity.json') }`. */
export function provideCfEntities(entries: Entries<CfJsonLoader>): EnvironmentProviders {
  return provideEntries(CF_ENTITIES, entries);
}

/** Screen config JSON by screen id: `{ party: () => import('./party.screen.json') }`. */
export function provideCfScreens(entries: Entries<CfJsonLoader>): EnvironmentProviders {
  return provideEntries(CF_SCREENS, entries);
}

/**
 * Data sources by name. Classes, resolved through DI, so they may inject the app's HTTP service.
 * Each class is also provided here, so it needs no `providedIn`.
 */
export function provideCfDataSources(entries: Entries<Type<CfDataSource<Row>>>): EnvironmentProviders {
  return makeEnvironmentProviders([provideEntries(CF_DATA_SOURCES, entries), ...Object.values(entries)]);
}

/** Report sources by name (classes, provided here like data sources). */
export function provideCfReportSources(entries: Entries<Type<CfReportSource>>): EnvironmentProviders {
  return makeEnvironmentProviders([provideEntries(CF_REPORT_SOURCES, entries), ...Object.values(entries)]);
}

function merge<V>(batches: readonly Entries<V>[] | null): Entries<V> {
  return Object.assign({}, ...(batches ?? []));
}

/** `import('./x.json')` resolves to `{ default: {...} }`; an API loader returns the object itself. */
async function loadJson(loader: CfJsonLoader): Promise<unknown> {
  const loaded = await loader();
  return loaded && typeof loaded === 'object' && 'default' in loaded ? (loaded as { default: unknown }).default : loaded;
}

/** Read side of the template registries. */
@Injectable({ providedIn: 'root' })
export class CfTemplateRegistry {
  private readonly injector = inject(Injector);
  private readonly entityLoaders = merge(inject(CF_ENTITIES, { optional: true }));
  private readonly screenLoaders = merge(inject(CF_SCREENS, { optional: true }));
  private readonly dataSources = merge(inject(CF_DATA_SOURCES, { optional: true }));
  private readonly reportSources = merge(inject(CF_REPORT_SOURCES, { optional: true }));
  /** Entities are shared by screens: load each once. */
  private readonly entityCache = new Map<string, Promise<EntityDef | undefined>>();

  /** Every registered screen id (a spec validates them all). */
  screenIds(): string[] {
    return Object.keys(this.screenLoaders);
  }

  /** The raw config (unknown until validateScreenConfig checks it), or undefined for an unknown id. */
  async screen(id: string): Promise<unknown> {
    const loader = this.screenLoaders[id];
    return loader ? loadJson(loader) : undefined;
  }

  entity(name: string): Promise<EntityDef | undefined> {
    let cached = this.entityCache.get(name);
    if (!cached) {
      const loader = this.entityLoaders[name];
      cached = loader ? (loadJson(loader) as Promise<EntityDef>) : Promise.resolve(undefined);
      this.entityCache.set(name, cached);
    }
    return cached;
  }

  hasDataSource(name: string): boolean {
    return name in this.dataSources;
  }

  hasReportSource(name: string): boolean {
    return name in this.reportSources;
  }

  dataSource(name: string): CfDataSource<Row> {
    const type = this.dataSources[name];
    if (!type) throw new Error(`cf-ui: no data source '${name}' registered (provideCfDataSources).`);
    return this.injector.get(type);
  }

  reportSource(name: string): CfReportSource {
    const type = this.reportSources[name];
    if (!type) throw new Error(`cf-ui: no report source '${name}' registered (provideCfReportSources).`);
    return this.injector.get(type);
  }
}
