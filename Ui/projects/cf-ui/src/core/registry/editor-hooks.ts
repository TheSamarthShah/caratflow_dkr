import { computed, signal } from '@angular/core';
import { CfEditorHooks, CfFieldContext } from './types';

/**
 * The host half of CfFieldContext's `pending` / `flush` / `claim`. Every host (cf-form, cf-grid, a test)
 * spreads one of these into the context it builds; the editor fills it through claim().
 */
export function createEditorHooks(): Pick<CfFieldContext, 'pending' | 'flush' | 'claim'> {
  const hooks = signal<CfEditorHooks>({});
  return {
    pending: computed(() => hooks().pending?.() ?? ''),
    flush: async () => (await hooks().flush?.()) ?? true,
    claim: (next) => hooks.set(next),
  };
}
