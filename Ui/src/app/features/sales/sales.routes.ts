import { Routes } from '@angular/router';
import { cfUnsavedChangesGuard } from '@cf/ui/templates';

/**
 * Billing counter (lazy chunk). ONE route for a new bill (`bill/new`) and a stored one (`bill/42`): after the first
 * save the screen moves its own URL from `new` to the bill's id, and with one route config the router keeps the same
 * component, so nothing on the screen is lost.
 */
export const SALES_ROUTES: Routes = [
  {
    path: 'bill/:id',
    loadComponent: () => import('./bill/bill').then((m) => m.Bill),
    canDeactivate: [cfUnsavedChangesGuard],
  },
  { path: '', pathMatch: 'full', redirectTo: 'bill/new' },
];
