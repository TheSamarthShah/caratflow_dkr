import { Provider } from '@angular/core';
import { MAT_FORM_FIELD_DEFAULT_OPTIONS, MatFormFieldDefaultOptions } from '@angular/material/form-field';

/** How every mat-form-field in the library looks: outlined, the hint/error line only takes room when used. */
export const CF_FORM_FIELD_DEFAULTS: MatFormFieldDefaultOptions = { appearance: 'outline', subscriptSizing: 'dynamic' };

/**
 * The defaults above, for the `viewProviders` of a component whose template has a mat-form-field.
 *
 * Why per component and not once in app.config: importing MAT_FORM_FIELD_DEFAULT_OPTIONS at start pulls the
 * whole form-field module and `@angular/forms` (≈105 kB) into the initial bundle, although the start screen has
 * no form field. Only the lookup dialog and the grid column filter use mat-form-field (editors draw plain
 * inputs), and both are lazy, so the import now travels with them.
 */
export function provideCfFormFieldDefaults(): Provider {
  return { provide: MAT_FORM_FIELD_DEFAULT_OPTIONS, useValue: CF_FORM_FIELD_DEFAULTS };
}
