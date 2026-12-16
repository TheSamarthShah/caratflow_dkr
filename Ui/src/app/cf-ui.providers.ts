import { EnvironmentProviders, Provider, inject, makeEnvironmentProviders } from '@angular/core';
import { CF_ERROR_LOGGER, CF_TEXT_RESOLVER, provideCfEditors, provideCfLookupSource, provideCfValidators } from '@cf/ui/core';
import { provideCfBuiltIns } from '@cf/ui/editors';
import { ClientLogService } from './core/services/client-log.service';
import { MessageService } from './core/services/message.service';
import { AppLookupSource } from './core/data/app-lookup.source';
import { provideMasterScreens } from './features/masters/masters.providers';
import { huidValidator } from './shared/editors/huid-editor/huid.validator';
import { gstinValidator, panValidator } from './shared/validators/gst.validators';

/**
 * The single place where CaratFlow plugs into the @cf/ui library.
 * The library only knows the tokens; this file says what they mean in this app.
 *
 * makeEnvironmentProviders: wraps app-level providers so they can only go into
 * app.config / route providers, never into a component's `providers` array by mistake.
 *
 * Domain editors/validators are registered HERE (app-wide), not in route providers:
 * CfRegistry lives in the root injector and only sees root-level registrations.
 */
export function provideCfUi(): EnvironmentProviders {
  const providers: Provider[] = [
    {
      provide: CF_TEXT_RESOLVER,
      useFactory: () => {
        const messages = inject(MessageService);
        return (code: string, params?: Record<string, unknown>) => messages.resolve(code, params).text;
      },
    },
    {
      provide: CF_ERROR_LOGGER,
      useFactory: () => {
        const log = inject(ClientLogService);
        return (error: unknown, context?: string) => log.logError(error, context);
      },
    },
  ];
  return makeEnvironmentProviders([
    providers,
    // Built-in editors + formatters + the business-date adapter ('YYYY-MM-DD' strings, dd/MM/yyyy on screen).
    provideCfBuiltIns(),
    // Jewellery-specific field types. The loader is a dynamic import(): the editor's code is only
    // downloaded the first time a form shows a 'huid' field (lazy chunk).
    provideCfEditors({ huid: () => import('./shared/editors/huid-editor/huid-editor').then((m) => m.HuidEditor) }),
    provideCfValidators({ huid: huidValidator, gstin: gstinValidator, pan: panValidator }),
    // Every lookup field searches through POST /api/lookup/{id} (a route may provide its own, e.g. the playground's fake).
    provideCfLookupSource(AppLookupSource),
    // JSON master and report screens (/s/:screenId).
    provideMasterScreens(),
  ]);
}
