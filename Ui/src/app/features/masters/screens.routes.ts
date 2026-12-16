import { Routes } from '@angular/router';
import { CfScreenHost, cfUnsavedChangesGuard } from '@cf/ui/templates';

/**
 * /s/:screenId renders a JSON master or report screen. `withComponentInputBinding()` (app.config) passes
 * the route parameter as cf-screen-host's `screenId` input. Lazy (loadChildren), so the templates and
 * the confirm dialog stay out of the initial bundle.
 */
export const SCREEN_ROUTES: Routes = [
  { path: ':screenId', component: CfScreenHost, canDeactivate: [cfUnsavedChangesGuard] },
];
