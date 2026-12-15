import { computed, inject, resource, Signal } from '@angular/core';
import { CF_ERROR_LOGGER, CfFieldContext, CfRegistry, Option } from '@cf/ui/core';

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
