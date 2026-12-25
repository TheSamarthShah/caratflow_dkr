import { Routes } from '@angular/router';

/** The owner's evening summary (D23), its own lazy chunk. `:day` binds to SummaryDay's input; without it: the latest one. */
export const SUMMARY_ROUTES: Routes = [
  { path: '', pathMatch: 'full', title: 'SUMMARY_TITLE', loadComponent: () => import('./summary-day/summary-day').then((m) => m.SummaryDay) },
  { path: 'settings', title: 'SUMMARY_SETTINGS_TITLE', loadComponent: () => import('./summary-settings/summary-settings').then((m) => m.SummarySettings) },
  { path: ':day', title: 'SUMMARY_TITLE', loadComponent: () => import('./summary-day/summary-day').then((m) => m.SummaryDay) },
];
