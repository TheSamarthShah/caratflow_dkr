import { isDevMode } from '@angular/core';
import { Routes } from '@angular/router';
import { signedInGuard } from './core/auth/signed-in.guard';
import { Home } from './features/home/home';
import { AppLayout } from './layout/app-layout';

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
    // The app frame (top bar + menu) around home and every business screen.
    path: '',
    component: AppLayout,
    children: [
      { path: '', pathMatch: 'full', component: Home },
      {
        path: 's',
        canActivate: [signedInGuard],
        loadChildren: () => import('./features/masters/screens.routes').then((m) => m.SCREEN_ROUTES),
      },
      {
        path: 'stock',
        canActivate: [signedInGuard],
        loadChildren: () => import('./features/stock/stock.routes').then((m) => m.STOCK_ROUTES),
      },
      {
        path: 'sales',
        canActivate: [signedInGuard],
        loadChildren: () => import('./features/sales/sales.routes').then((m) => m.SALES_ROUTES),
      },
      {
        path: 'account/password',
        canActivate: [signedInGuard],
        loadComponent: () => import('./features/account/change-password/change-password').then((m) => m.ChangePassword),
      },
    ],
  },
  // Playgrounds bring their own cf-app-shell, so they stay outside the frame.
  ...(isDevMode() ? devRoutes : []),
  { path: '**', redirectTo: '' },
];
