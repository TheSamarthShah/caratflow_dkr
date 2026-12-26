import { Routes } from '@angular/router';
import { Permission } from '../../core/auth/permissions';
import { permitted } from '../../core/auth/permitted.guard';
import type { ReceiptEntry } from './receipt-entry/receipt-entry';

const receiptEntry = {
  loadComponent: () => import('./receipt-entry/receipt-entry').then((m) => m.ReceiptEntry),
  // "Discard changes?" is the wrong question while a receipt has no answer, so the screen asks itself.
  canDeactivate: [(screen: ReceiptEntry | null) => screen?.mayLeave() ?? true],
};

/**
 * Customers' accounts and receipts (D24). A page the role may not use does not match, so a typed address says "This page
 * doesn't exist"; the API refuses the same with 403. Route data, params and `?party=42` bind to inputs (withComponentInputBinding).
 */
export const UDHAAR_ROUTES: Routes = [
  { path: 'receipt/new', title: 'RECEIPT_NEW', canMatch: [permitted(Permission.udhaarReceive)], ...receiptEntry },
  { path: 'pay-back/new', title: 'PAY_BACK_NEW', canMatch: [permitted(Permission.udhaarCorrect)], data: { payBack: true }, ...receiptEntry },
  { path: 'receipts/:id', title: 'RECEIPT_TITLE', canMatch: [permitted(Permission.udhaarView)], loadComponent: () => import('./receipt-view/receipt-view').then((m) => m.ReceiptView) },
  // Without an id the page asks for the customer first.
  { path: 'account', title: 'ACCOUNT_TITLE', canMatch: [permitted(Permission.udhaarView)], loadComponent: () => import('./account/account').then((m) => m.AccountPage) },
  { path: 'account/:id', title: 'ACCOUNT_TITLE', canMatch: [permitted(Permission.udhaarView)], loadComponent: () => import('./account/account').then((m) => m.AccountPage) },
  { path: 'owing', title: 'OWING_TITLE', canMatch: [permitted(Permission.udhaarList)], loadComponent: () => import('./owing/owing').then((m) => m.Owing) },
  { path: '', pathMatch: 'full', redirectTo: 'account' },
];
