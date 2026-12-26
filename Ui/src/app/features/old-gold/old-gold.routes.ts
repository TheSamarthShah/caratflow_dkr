import { Routes } from '@angular/router';
import { Permission } from '../../core/auth/permissions';
import { permitted } from '../../core/auth/permitted.guard';
import type { OldGoldBatchPage } from './batch/batch';
import type { OldGoldSend } from './send/send';
import type { OldGoldWeigh } from './weigh/weigh';

/** The old gold book (D22): the blind second weighing for everyone who bills, the book for those who may see the figures. */
export const OLD_GOLD_ROUTES: Routes = [
  {
    path: 'weigh', title: 'OLD_GOLD_WEIGH_TITLE', canMatch: [permitted(Permission.oldGoldCheck)],
    loadComponent: () => import('./weigh/weigh').then((m) => m.OldGoldWeigh),
    canDeactivate: [(screen: OldGoldWeigh | null) => screen?.mayLeave() ?? true],
  },
  { path: '', pathMatch: 'full', title: 'OLD_GOLD_TITLE', canMatch: [permitted(Permission.oldGoldView)], loadComponent: () => import('./book/book').then((m) => m.OldGoldBook) },
  // Leaving the safe (step 2): send out, what is out, one batch with its result.
  {
    path: 'send', title: 'OLD_GOLD_SEND_TITLE', canMatch: [permitted(Permission.oldGoldSend)],
    loadComponent: () => import('./send/send').then((m) => m.OldGoldSend), canDeactivate: [(screen: OldGoldSend | null) => screen?.mayLeave() ?? true],
  },
  { path: 'batches', title: 'OLD_GOLD_BATCHES_TITLE', canMatch: [permitted(Permission.oldGoldView)], loadComponent: () => import('./batches/batches').then((m) => m.OldGoldBatches) },
  {
    path: 'batches/:id', title: 'OLD_GOLD_BATCH_TITLE', canMatch: [permitted(Permission.oldGoldView)],
    loadComponent: () => import('./batch/batch').then((m) => m.OldGoldBatchPage), canDeactivate: [(screen: OldGoldBatchPage | null) => screen?.mayLeave() ?? true],
  },
  { path: ':id', title: 'OLD_GOLD_TITLE', canMatch: [permitted(Permission.oldGoldView)], loadComponent: () => import('./book/book').then((m) => m.OldGoldBook) },
];
