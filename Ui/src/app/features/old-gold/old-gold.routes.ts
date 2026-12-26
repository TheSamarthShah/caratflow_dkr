import { Routes } from '@angular/router';
import { Permission } from '../../core/auth/permissions';
import { permitted } from '../../core/auth/permitted.guard';
import type { OldGoldWeigh } from './weigh/weigh';

/** The old gold book (D22): the blind second weighing for everyone who bills, the book for those who may see the figures. */
export const OLD_GOLD_ROUTES: Routes = [
  {
    path: 'weigh', title: 'OLD_GOLD_WEIGH_TITLE', canMatch: [permitted(Permission.oldGoldCheck)],
    loadComponent: () => import('./weigh/weigh').then((m) => m.OldGoldWeigh),
    canDeactivate: [(screen: OldGoldWeigh | null) => screen?.mayLeave() ?? true],
  },
  { path: '', pathMatch: 'full', title: 'OLD_GOLD_TITLE', canMatch: [permitted(Permission.oldGoldView)], loadComponent: () => import('./book/book').then((m) => m.OldGoldBook) },
  { path: ':id', title: 'OLD_GOLD_TITLE', canMatch: [permitted(Permission.oldGoldView)], loadComponent: () => import('./book/book').then((m) => m.OldGoldBook) },
];
