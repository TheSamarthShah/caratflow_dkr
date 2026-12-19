import {
  createEnvironmentInjector,
  EnvironmentInjector,
  EnvironmentProviders,
  inject,
  Injectable,
  InjectionToken,
  makeEnvironmentProviders,
  Type,
} from '@angular/core';
import { CfDataSource, EntityDef, FieldMessage, GridQuery, ScreenConfig } from '@cf/ui/core';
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

/** What a master command gets: the open, saved record as the server last sent it. */
export interface CfMasterCommandContext {
  screenId: string;
  /** Row key of the open record. */
  recordKey: unknown;
  /** The record as last loaded (a copy: the handler can't change the form through it). */
  record: Readonly<Row>;
}

/** `reload`: read the record and the list again (the command changed something on the server). */
export interface CfMasterCommandResult {
  reload?: boolean;
}

/**
 * A master screen's extra action (MasterScreenConfig.commands). The app implements it: it may open its own
 * dialog and call its own API, like a data source. Throw only for real failures; a user who cancels returns.
 */
export interface CfMasterCommand {
  run(context: CfMasterCommandContext): Promise<CfMasterCommandResult | void>;
}

/**
 * A loader returns the JSON (or the module that wraps it): `() => import('./party.screen.json')`.
 * A dynamic import keeps each screen in its own lazy chunk; later the loader can call the API instead.
 */
export type CfJsonLoader = () => unknown;

/**
 * A loader returns the class of a data source, report source or command:
 * `() => import('./party.data-source').then((m) => m.PartyDataSource)`. Like the JSON loaders, the dynamic import
 * keeps the class, and everything it imports (a dialog, Material modules), out of the initial bundle: it is
 * downloaded the first time a screen that names it opens.
 */
export type CfTypeLoader<T> = () => Promise<Type<T>>;

type Entries<V> = Readonly<Record<string, V>>;

export const CF_ENTITIES = new InjectionToken<Entries<CfJsonLoader>[]>('CF_ENTITIES');
export const CF_SCREENS = new InjectionToken<Entries<CfJsonLoader>[]>('CF_SCREENS');
export const CF_DATA_SOURCES = new InjectionToken<Entries<CfTypeLoader<CfDataSource<Row>>>[]>('CF_DATA_SOURCES');
export const CF_REPORT_SOURCES = new InjectionToken<Entries<CfTypeLoader<CfReportSource>>[]>('CF_REPORT_SOURCES');
export const CF_MASTER_COMMANDS = new InjectionToken<Entries<CfTypeLoader<CfMasterCommand>>[]>('CF_MASTER_COMMANDS');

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
 * Data sources by name, as lazy loaders of their class (`CfTypeLoader`). The class is created through DI the
 * first time a screen needs it (one instance per app), so it may inject the app's services; it needs no
 * `providedIn`.
 */
export function provideCfDataSources(entries: Entries<CfTypeLoader<CfDataSource<Row>>>): EnvironmentProviders {
  return provideEntries(CF_DATA_SOURCES, entries);
}

/** Report sources by name (lazy loaders, like data sources). */
export function provideCfReportSources(entries: Entries<CfTypeLoader<CfReportSource>>): EnvironmentProviders {
  return provideEntries(CF_REPORT_SOURCES, entries);
}

/** Master command handlers by name (lazy loaders, like data sources). */
export function provideCfMasterCommands(entries: Entries<CfTypeLoader<CfMasterCommand>>): EnvironmentProviders {
  return provideEntries(CF_MASTER_COMMANDS, entries);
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
  private readonly environment = inject(EnvironmentInjector);
  private readonly entityLoaders = merge(inject(CF_ENTITIES, { optional: true }));
  private readonly screenLoaders = merge(inject(CF_SCREENS, { optional: true }));
  private readonly dataSources = merge(inject(CF_DATA_SOURCES, { optional: true }));
  private readonly reportSources = merge(inject(CF_REPORT_SOURCES, { optional: true }));
  private readonly commands = merge(inject(CF_MASTER_COMMANDS, { optional: true }));
  /** Entities are shared by screens: load each once. */
  private readonly entityCache = new Map<string, Promise<EntityDef | undefined>>();
  /** Loaded instances by registry + name ('data:party'); filled by load(), read by the sync getters. */
  private readonly instances = new Map<string, unknown>();
  private readonly loading = new Map<string, Promise<unknown>>();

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

  hasCommand(name: string): boolean {
    return name in this.commands;
  }

  /**
   * Downloads and creates everything a (validated) screen config names: its data source or report source and
   * its commands. resolveScreen awaits this before the screen renders, so the getters below stay synchronous
   * (the templates read them inside computed()).
   */
  async prepare(config: ScreenConfig): Promise<void> {
    if (config.kind === 'master') {
      await Promise.all([
        this.load('data', config.dataSource, this.dataSources),
        ...(config.commands ?? []).map((c) => this.load('command', c.command, this.commands)),
      ]);
    } else {
      await this.load('report', config.dataSource, this.reportSources);
    }
  }

  command(name: string): CfMasterCommand {
    return this.loaded('command', name, 'master command', 'provideCfMasterCommands');
  }

  dataSource(name: string): CfDataSource<Row> {
    return this.loaded('data', name, 'data source', 'provideCfDataSources');
  }

  reportSource(name: string): CfReportSource {
    return this.loaded('report', name, 'report source', 'provideCfReportSources');
  }

  private load<T>(kind: string, name: string, loaders: Entries<CfTypeLoader<T>>): Promise<unknown> {
    const key = `${kind}:${name}`;
    let pending = this.loading.get(key);
    if (!pending) {
      const loader = loaders[name];
      if (!loader) return Promise.resolve(); // validateScreenConfig already reported it
      pending = loader().then((type) => {
        // A child injector of the root one: the class gets the app's services, like a root provider would.
        const instance = createEnvironmentInjector([type], this.environment).get(type);
        this.instances.set(key, instance);
        return instance;
      });
      // A failed download (offline) must not stick: the next open tries again.
      pending.catch(() => this.loading.delete(key));
      this.loading.set(key, pending);
    }
    return pending;
  }

  private loaded<T>(kind: string, name: string, what: string, provider: string): T {
    const key = `${kind}:${name}`;
    if (this.instances.has(key)) return this.instances.get(key) as T;
    const registered = kind === 'data' ? this.dataSources : kind === 'report' ? this.reportSources : this.commands;
    throw new Error(name in registered
      ? `cf-ui: ${what} '${name}' is not loaded yet (resolveScreen loads it before the screen renders).`
      : `cf-ui: no ${what} '${name}' registered (${provider}).`);
  }
}
