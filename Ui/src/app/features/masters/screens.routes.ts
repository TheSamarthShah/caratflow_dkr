import { inject } from '@angular/core';
import { CanMatchFn, ResolveFn, Routes } from '@angular/router';
import { CfScreenHost, CfTemplateRegistry, cfUnsavedChangesGuard } from '@cf/ui/templates';

/**
 * Only a registered screen id matches. Any other id falls through to the frame's '**' route, so /s/nope shows the
 * same "This page doesn't exist" as any unknown address, not a technical configuration error.
 * canMatch runs before the route is chosen: returning false makes the router try the next routes.
 */
const registeredScreen: CanMatchFn = (_route, segments) =>
  inject(CfTemplateRegistry).screenIds().includes(segments[0]?.path ?? '');

/** The screen config's own `title` key (e.g. PARTY_TITLE) for the tab title. Never throws: no title is fine. */
const screenTitle: ResolveFn<string> = async (route) => {
  try {
    const config = await inject(CfTemplateRegistry).screen(route.paramMap.get('screenId') ?? '');
    const title = (config as { title?: unknown } | undefined)?.title;
    return typeof title === 'string' ? title : '';
  } catch {
    return '';
  }
};

/**
 * /s/:screenId renders a JSON master or report screen. `withComponentInputBinding()` (app.config) passes
 * the route parameter as cf-screen-host's `screenId` input. Lazy (loadChildren), so the templates and
 * the confirm dialog stay out of the initial bundle.
 */
export const SCREEN_ROUTES: Routes = [
  {
    path: ':screenId',
    canMatch: [registeredScreen],
    title: screenTitle,
    component: CfScreenHost,
    canDeactivate: [cfUnsavedChangesGuard],
  },
];
