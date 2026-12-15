import { EnvironmentProviders, makeEnvironmentProviders } from '@angular/core';
import { provideCfEditors, provideCfFormatters } from '@cf/ui/core';
import { provideDateOnlyAdapter } from '@cf/ui/date';
import { builtInFormatters } from './formatters';

/**
 * Registers the built-in editors and formatters exactly like an app registers its own
 * (no special path), plus the business-date adapter the date editors need.
 * Call it FIRST in the app's providers, so the app's own registrations can replace any built-in.
 *
 * LAZY loaders (dynamic `import()`): each editor and the Material modules it needs (datepicker,
 * select, …) become separate chunks, downloaded the first time a form needs them and cached after.
 * Registering them in app.config therefore costs the initial bundle nothing. cf-form waits until
 * all of a form's editors are loaded before it renders, so fields never pop in one by one.
 */
export function provideCfBuiltIns(): EnvironmentProviders {
  return makeEnvironmentProviders([
    provideCfEditors({
      text: () => import('./text-editor/text-editor').then((m) => m.CfTextEditor),
      textarea: () => import('./textarea-editor/textarea-editor').then((m) => m.CfTextareaEditor),
      number: () => import('./number-editor/number-editor').then((m) => m.CfNumberEditor),
      date: () => import('./date-editor/date-editor').then((m) => m.CfDateEditor),
      datetime: () => import('./datetime-editor/datetime-editor').then((m) => m.CfDatetimeEditor),
      select: () => import('./select-editor/select-editor').then((m) => m.CfSelectEditor),
      multiselect: () => import('./select-editor/select-editor').then((m) => m.CfSelectEditor),
      radio: () => import('./radio-editor/radio-editor').then((m) => m.CfRadioEditor),
      checkbox: () => import('./checkbox-editor/checkbox-editor').then((m) => m.CfCheckboxEditor),
      // cf-lookup is also usable on its own; as an editor it searches through the app's CfLookupSource.
      lookup: () => import('./lookup/cf-lookup').then((m) => m.CfLookup),
      // Storage fallbacks: a custom type with no editor of its own uses these ('weight' → number).
      boolean: () => import('./checkbox-editor/checkbox-editor').then((m) => m.CfCheckboxEditor),
      array: () => import('./select-editor/select-editor').then((m) => m.CfSelectEditor),
    }),
    provideCfFormatters(builtInFormatters),
    ...provideDateOnlyAdapter(),
  ]);
}
