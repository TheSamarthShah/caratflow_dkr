import { Routes } from '@angular/router';

/** Day close (D21), its own lazy chunk. `days/:day` binds `day` to CashDayView's input through withComponentInputBinding(). */
export const CASH_ROUTES: Routes = [
  { path: 'close', title: 'CASH_CLOSE_TITLE', loadComponent: () => import('./cash-close/cash-close').then((m) => m.CashClose) },
  { path: 'entries', title: 'CASH_ENTRIES_TITLE', loadComponent: () => import('./cash-entries/cash-entries').then((m) => m.CashEntries) },
  { path: 'days', title: 'CASH_DAYS_TITLE', loadComponent: () => import('./cash-days/cash-days').then((m) => m.CashDays) },
  { path: 'days/:day', title: 'CASH_DAY_TITLE', loadComponent: () => import('./cash-day/cash-day').then((m) => m.CashDayView) },
];
