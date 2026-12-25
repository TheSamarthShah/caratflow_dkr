import { Routes } from '@angular/router';
import type { ReceiptEntry } from './receipt-entry/receipt-entry';

const receiptEntry = {
  loadComponent: () => import('./receipt-entry/receipt-entry').then((m) => m.ReceiptEntry),
  // "Discard changes?" is the wrong question while a receipt has no answer, so the screen asks itself.
  canDeactivate: [(screen: ReceiptEntry | null) => screen?.mayLeave() ?? true],
};

/** Customers' accounts and receipts (D24). Route data, params and `?party=42` bind to inputs (withComponentInputBinding). */
export const UDHAAR_ROUTES: Routes = [
  { path: 'receipt/new', title: 'RECEIPT_NEW', ...receiptEntry },
  { path: 'pay-back/new', title: 'PAY_BACK_NEW', data: { payBack: true }, ...receiptEntry },
  { path: 'receipts/:id', title: 'RECEIPT_TITLE', loadComponent: () => import('./receipt-view/receipt-view').then((m) => m.ReceiptView) },
  // Without an id the page asks for the customer first.
  { path: 'account', title: 'ACCOUNT_TITLE', loadComponent: () => import('./account/account').then((m) => m.AccountPage) },
  { path: 'account/:id', title: 'ACCOUNT_TITLE', loadComponent: () => import('./account/account').then((m) => m.AccountPage) },
  { path: 'owing', title: 'OWING_TITLE', loadComponent: () => import('./owing/owing').then((m) => m.Owing) },
  { path: '', pathMatch: 'full', redirectTo: 'account' },
];
