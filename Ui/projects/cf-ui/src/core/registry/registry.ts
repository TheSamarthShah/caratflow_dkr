import {
  EnvironmentProviders,
  inject,
  Injectable,
  InjectionToken,
  makeEnvironmentProviders,
} from '@angular/core';
import { CfValidator, ValidatorMap } from '../engine/field-validation';
import { storageOf } from '../engine/normalize';
import { FieldDef } from '../models/field';
import { CfEditorLoader, CfFormatter, CfOptionSource } from './types';

/**
 * Registries: how an app extends cf-ui without editing it (docs/cf-ui-design.md §5).
 *
 * Each provide* function adds one batch to a MULTI provider token, so the library's built-ins
 * and the app's own entries can both register. Batches merge in registration order and a
 * later entry with the same name wins, so the app can replace a built-in editor.
 *
 * Pass a plain record, or a factory that returns one. The factory runs in an injection context
 * (it becomes a provider `useFactory`), so it may call inject():
 *   provideCfOptionSources(() => { const api = inject(Api); return { branches: () => api.branches() }; })
 */
type Entries<V> = Readonly<Record<string, V>>;
type EntriesOrFactory<V> = Entries<V> | (() => Entries<V>);

export const CF_EDITORS = new InjectionToken<Entries<CfEditorLoader>[]>('CF_EDITORS');
export const CF_FORMATTERS = new InjectionToken<Entries<CfFormatter>[]>('CF_FORMATTERS');
export const CF_VALIDATORS = new InjectionToken<Entries<CfValidator>[]>('CF_VALIDATORS');
export const CF_OPTION_SOURCES = new InjectionToken<Entries<CfOptionSource>[]>('CF_OPTION_SOURCES');

function provideEntries<V>(token: InjectionToken<Entries<V>[]>, entries: EntriesOrFactory<V>): EnvironmentProviders {
  // makeEnvironmentProviders: these may only go into app/route providers, never into a component.
  return makeEnvironmentProviders([
    typeof entries === 'function'
      ? { provide: token, multi: true, useFactory: entries }
      : { provide: token, multi: true, useValue: entries },
  ]);
}

/** Editors by field type, e.g. `{ weight: () => import('./weight-editor').then(m => m.WeightEditor) }`. */
export function provideCfEditors(entries: EntriesOrFactory<CfEditorLoader>): EnvironmentProviders {
  return provideEntries(CF_EDITORS, entries);
}

/** Formatters by field type, e.g. `{ weight: (v, def) => formatNumber(v, def.scale ?? 3) }`. */
export function provideCfFormatters(entries: EntriesOrFactory<CfFormatter>): EnvironmentProviders {
  return provideEntries(CF_FORMATTERS, entries);
}

/** Named validators used by `FieldDef.validators`, e.g. `{ gstin: v => ok(v) ? null : { code: 'GSTIN_INVALID' } }`. */
export function provideCfValidators(entries: EntriesOrFactory<CfValidator>): EnvironmentProviders {
  return provideEntries(CF_VALIDATORS, entries);
}

/** Named option sources used by `FieldDef.options = { source }`. */
export function provideCfOptionSources(entries: EntriesOrFactory<CfOptionSource>): EnvironmentProviders {
  return provideEntries(CF_OPTION_SOURCES, entries);
}

// No data-source registry on purpose (docs §0.7): components never load or save. Screen templates do.

function merge<V>(batches: readonly Entries<V>[] | null): Entries<V> {
  return Object.assign({}, ...(batches ?? []));
}

/** Read side of the registries. cf-form / cf-grid inject this; nothing else reads the tokens. */
@Injectable({ providedIn: 'root' })
export class CfRegistry {
  private readonly editors = merge(inject(CF_EDITORS, { optional: true }));
  private readonly formatters = merge(inject(CF_FORMATTERS, { optional: true }));
  private readonly optionSources = merge(inject(CF_OPTION_SOURCES, { optional: true }));
  /** Pass to FormEngine / GridChangeTracker as `validators`. */
  readonly validators: ValidatorMap = merge(inject(CF_VALIDATORS, { optional: true }));

  /** Editor for the field's type. A custom type without its own editor falls back to its storage's ('weight' → 'number'). */
  editorFor(def: FieldDef): CfEditorLoader | undefined {
    return this.editors[def.type] ?? this.editors[storageOf(def)];
  }

  /** Same fallback as editorFor. */
  formatterFor(def: FieldDef): CfFormatter | undefined {
    return this.formatters[def.type] ?? this.formatters[storageOf(def)];
  }

  optionSource(name: string): CfOptionSource | undefined {
    return this.optionSources[name];
  }
}
