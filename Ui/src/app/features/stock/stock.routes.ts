import { Routes } from '@angular/router';
import { cfUnsavedChangesGuard } from '@cf/ui/templates';
// A type only: it is gone after compiling, so the screen stays in its own lazy chunk.
import type { CountScan } from './count/count-scan/count-scan';

/**
 * Stock screens (lazy chunk). `stock/tag/:id` binds `id` to TagEntry's input through withComponentInputBinding().
 * The unsaved-changes guard asks before leaving a half-typed tag (TagEntry implements CfDirtyAware).
 */
export const STOCK_ROUTES: Routes = [
  { path: '', title: 'STOCK_TITLE', loadComponent: () => import('./stock-list/stock-list').then((m) => m.StockList) },
  // The scanning screen has no id: it always works on the branch's one open count, so a cashier can open it without the list.
  // Leaving sends the text in the scan box, and asks when scans still wait.
  {
    path: 'count',
    title: 'COUNT_MENU',
    loadComponent: () => import('./count/count-scan/count-scan').then((m) => m.CountScan),
    canDeactivate: [(screen: CountScan | null) => screen?.mayLeave() ?? true],
  },
  { path: 'counts', title: 'COUNTS_TITLE', loadComponent: () => import('./count/count-list/count-list').then((m) => m.CountList) },
  { path: 'counts/:id', title: 'COUNT_RESULT', loadComponent: () => import('./count/count-result/count-result').then((m) => m.CountResult) },
  {
    path: 'label-setup',
    title: 'LABEL_SETUP_TITLE',
    loadComponent: () => import('./label/label-setup/label-setup').then((m) => m.LabelSetup),
  },
  {
    path: 'tag/new',
    title: 'TAG_NEW',
    loadComponent: () => import('./tag-entry/tag-entry').then((m) => m.TagEntry),
    canDeactivate: [cfUnsavedChangesGuard],
  },
  {
    path: 'tag/:id',
    title: 'TAG_TITLE',
    loadComponent: () => import('./tag-entry/tag-entry').then((m) => m.TagEntry),
    canDeactivate: [cfUnsavedChangesGuard],
  },
];
