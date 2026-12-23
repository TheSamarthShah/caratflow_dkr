import { Routes } from '@angular/router';
import type { Bill } from './bill/bill';

/**
 * Billing counter (lazy chunk). ONE route for a new bill (`bill/new`) and a stored one (`bill/42`): after the first
 * save the screen moves its own URL from `new` to the bill's id, and with one route config the router keeps the same
 * component, so nothing on the screen is lost.
 */
export const SALES_ROUTES: Routes = [
  {
    path: 'bill/:id',
    // A posted bill puts its invoice number in the tab title itself (Bill shows it through PageTitle).
    title: 'BILL_TITLE',
    loadComponent: () => import('./bill/bill').then((m) => m.Bill),
    // Not cfUnsavedChangesGuard: "discard changes?" is the wrong question while a post or save has no answer.
    canDeactivate: [(bill: Bill | null) => bill?.mayLeave() ?? true],
  },
  // Posted bills list: its own lazy chunk. Its filters, page and row live in PostedBillsState (root), so back from a bill
  // finds the list as it was.
  { path: 'bills', title: 'BILLS_TITLE', loadComponent: () => import('./posted-bills/posted-bills').then((m) => m.PostedBills) },
  { path: '', pathMatch: 'full', redirectTo: 'bill/new' },
];
