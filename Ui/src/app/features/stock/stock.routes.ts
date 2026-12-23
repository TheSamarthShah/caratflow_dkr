import { Routes } from '@angular/router';
import { cfUnsavedChangesGuard } from '@cf/ui/templates';

/**
 * Stock screens (lazy chunk). `stock/tag/:id` binds `id` to TagEntry's input through withComponentInputBinding().
 * The unsaved-changes guard asks before leaving a half-typed tag (TagEntry implements CfDirtyAware).
 */
export const STOCK_ROUTES: Routes = [
  { path: '', title: 'STOCK_TITLE', loadComponent: () => import('./stock-list/stock-list').then((m) => m.StockList) },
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
