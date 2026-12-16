import { computed, effect, inject, resource, Signal, untracked } from '@angular/core';
import { CF_ERROR_LOGGER, CF_TEXT_RESOLVER, CfFieldContext, CfRegistry, Option, storageOf } from '@cf/ui/core';

/**
 * Options for select / multiselect / radio: the static list, or a named async source
 * (`options: { source: 'branches', params }`) loaded through the registry.
 *
 * `resource()` (stable in Angular 22) runs an async loader whenever its `params` signal changes
 * and exposes the result as signals (value, isLoading, error). Must be called in an injection context.
 */
export function injectOptions(ctx: Signal<Pick<CfFieldContext, 'def'>>): Signal<readonly Option[]> {
  const registry = inject(CfRegistry);
  const logError = inject(CF_ERROR_LOGGER);

  const source = computed(() => {
    const options = ctx().def.options;
    return options && !Array.isArray(options) ? options : undefined;
  });

  const loaded = resource({
    params: source, // undefined params = idle, the loader doesn't run
    loader: async ({ params }) => {
      const load = registry.optionSource(params.source);
      if (!load) {
        logError(new Error(`cf-ui: no option source '${params.source}' for field '${ctx().def.name}'`), 'cf-editors');
        return [];
      }
      return load(params.params);
    },
    defaultValue: [],
  });

  return computed(() => {
    const options = ctx().def.options;
    if (Array.isArray(options)) return options;
    return loaded.hasValue() ? loaded.value() : [];
  });
}

/**
 * A cell editor opened by typing (ctx.start) picks the first option whose label starts with the typed
 * text, like a native select's type-ahead. Waits for async options, then runs once. Call in a constructor.
 * A multiselect ignores it: one typed key can't say which of several values to add.
 */
export function startWithOption(ctx: Signal<CfFieldContext>, options: Signal<readonly Option[]>): void {
  const resolve = inject(CF_TEXT_RESOLVER);
  let done = false;
  effect(() => {
    const c = ctx();
    const list = options();
    if (done) return;
    const typed = c.start?.text.trim().toLocaleLowerCase();
    if (!typed || storageOf(c.def) === 'array') {
      done = true;
      return;
    }
    if (!list.length) return; // async options still loading
    done = true;
    const match = list.find((o) => resolve(o.label).toLocaleLowerCase().startsWith(typed));
    if (match) untracked(() => c.set(match.code));
  });
}
