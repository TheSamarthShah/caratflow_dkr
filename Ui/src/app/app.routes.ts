import { isDevMode } from '@angular/core';
import { Routes } from '@angular/router';
import { signedInGuard } from './core/auth/signed-in.guard';
import { Home } from './features/home/home';
import { AppLayout } from './layout/app-layout';

/**
 * Developer-only screens. isDevMode() is false in production builds, so these routes don't exist there.
 * `title` on a route is a message key: PageTitle (a TitleStrategy) turns it into "Grid playground · CaratFlow".
 */
const devRoutes: Routes = [
  {
    path: 'dev/tag-playground',
    title: 'MENU_DEV_TAG',
    loadChildren: () => import('./features/dev/form-playground/form-playground.routes').then(m => m.TAG_PLAYGROUND_ROUTES),
  },
  {
    path: 'dev/grid-playground',
    title: 'MENU_DEV_GRID',
    loadComponent: () => import('./features/dev/grid-playground/grid-playground').then(m => m.GridPlayground),
  },
  {
    path: 'dev/form-playground',
    title: 'MENU_DEV_FORM',
    // loadChildren: the playground, its fake lookup source and their providers are one lazy chunk.
    loadChildren: () => import('./features/dev/form-playground/form-playground.routes').then((m) => m.FORM_PLAYGROUND_ROUTES),
  },
  {
    // The printed tax invoice with a made-up bill, for real PDFs from headless Chrome (D18 "Printing").
    path: 'dev/bill-print',
    loadComponent: () => import('./features/dev/bill-print-preview/bill-print-preview').then((m) => m.BillPrintPreview),
  },
  {
    // Labels with made-up pieces, for real PDFs from headless Chrome (D26).
    path: 'dev/labels',
    loadComponent: () => import('./features/dev/label-preview/label-preview').then((m) => m.LabelPreview),
  },
];

export const routes: Routes = [
  // Playgrounds bring their own cf-app-shell, so they stay outside the frame. They come FIRST: the frame's route
  // (path '') ends in a '**' child that would otherwise take /dev/* too.
  ...(isDevMode() ? devRoutes : []),
  {
    // The app frame (top bar + menu) around home and every business screen.
    path: '',
    component: AppLayout,
    children: [
      { path: '', pathMatch: 'full', component: Home, title: 'MENU_HOME' },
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
        path: 'cash',
        canActivate: [signedInGuard],
        loadChildren: () => import('./features/cash/cash.routes').then((m) => m.CASH_ROUTES),
      },
      {
        path: 'udhaar',
        canActivate: [signedInGuard],
        loadChildren: () => import('./features/udhaar/udhaar.routes').then((m) => m.UDHAAR_ROUTES),
      },
      {
        path: 'old-gold',
        canActivate: [signedInGuard],
        loadChildren: () => import('./features/old-gold/old-gold.routes').then((m) => m.OLD_GOLD_ROUTES),
      },
      {
        path: 'purchases',
        canActivate: [signedInGuard],
        loadChildren: () => import('./features/purchases/purchases.routes').then((m) => m.PURCHASE_ROUTES),
      },
      {
        path: 'summary',
        canActivate: [signedInGuard],
        loadChildren: () => import('./features/summary/summary.routes').then((m) => m.SUMMARY_ROUTES),
      },
      {
        path: 'account/password',
        title: 'PASSWORD_CHANGE_TITLE',
        canActivate: [signedInGuard],
        loadComponent: () => import('./features/account/change-password/change-password').then((m) => m.ChangePassword),
      },
      // Any other address (also an unknown JSON screen id, see screens.routes.ts): "This page doesn't exist", inside
      // the frame. Not a silent redirect home: the user should see that the address was wrong.
      {
        path: '**',
        title: 'PAGE_NOT_FOUND_TITLE',
        loadComponent: () => import('./features/not-found/not-found').then((m) => m.NotFound),
      },
    ],
  },
];
