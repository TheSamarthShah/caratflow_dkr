import { computed, signal } from '@angular/core';
import { CfEditorHooks, CfFieldContext } from './types';

/**
 * The host half of CfFieldContext's `pending` / `flush` / `settle` / `claim`. Every host (cf-form, cf-grid, a test)
 * spreads one of these into the context it builds; the editor fills it through claim().
 */
export function createEditorHooks(): Pick<CfFieldContext, 'pending' | 'flush' | 'settle' | 'claim'> {
  const hooks = signal<CfEditorHooks>({});
  return {
    pending: computed(() => hooks().pending?.() ?? ''),
    flush: async (reason = 'submit') => (await hooks().flush?.(reason)) ?? true,
    settle: async () => (await hooks().settle?.()) ?? true,
    claim: (next) => hooks.set(next),
  };
}
