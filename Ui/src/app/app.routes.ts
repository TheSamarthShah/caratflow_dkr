import { isDevMode } from '@angular/core';
import { Routes } from '@angular/router';

/** Developer-only screens. isDevMode() is false in production builds, so these routes don't exist there. */
const devRoutes: Routes = [
  {
    path: 'dev/tag-playground',
    loadChildren: () => import('./features/dev/form-playground/form-playground.routes').then(m => m.TAG_PLAYGROUND_ROUTES),
  },
  {
    path: 'dev/grid-playground',
    loadComponent: () => import('./features/dev/grid-playground/grid-playground').then(m => m.GridPlayground),
  },
  {
    path: 'dev/form-playground',
    // loadChildren: the playground, its fake lookup source and their providers are one lazy chunk.
    loadChildren: () => import('./features/dev/form-playground/form-playground.routes').then((m) => m.FORM_PLAYGROUND_ROUTES),
  },
];

export const routes: Routes = [
  {
    path: 's',
    loadChildren: () => import('./features/masters/screens.routes').then((m) => m.SCREEN_ROUTES),
  },
  ...(isDevMode() ? devRoutes : []),
];
