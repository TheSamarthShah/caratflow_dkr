import { Routes } from '@angular/router';
import { Permission } from '../../core/auth/permissions';
import { permitted } from '../../core/auth/permitted.guard';
import type { PurchaseEntry } from './entry/entry';

/** Suppliers' bills (D27). As on the udhaar pages, an address the role may not use doesn't match: "This page doesn't exist". */
export const PURCHASE_ROUTES: Routes = [
  {
    path: 'new', title: 'PURCHASE_NEW', canMatch: [permitted(Permission.purchaseEdit)],
    loadComponent: () => import('./entry/entry').then((m) => m.PurchaseEntry), canDeactivate: [(screen: PurchaseEntry | null) => screen?.mayLeave() ?? true],
  },
  { path: 'accounts', title: 'SUPPLIER_ACCOUNT_TITLE', canMatch: [permitted(Permission.purchaseView)], loadComponent: () => import('./account/account').then((m) => m.SupplierAccountPage) },
  { path: 'accounts/:id', title: 'SUPPLIER_ACCOUNT_TITLE', canMatch: [permitted(Permission.purchaseView)], loadComponent: () => import('./account/account').then((m) => m.SupplierAccountPage) },
  { path: '', pathMatch: 'full', title: 'PURCHASES_TITLE', canMatch: [permitted(Permission.purchaseView)], loadComponent: () => import('./bills/bills').then((m) => m.PurchaseBills) },
  { path: ':id', title: 'PURCHASE_TITLE', canMatch: [permitted(Permission.purchaseView)], loadComponent: () => import('./bill/bill').then((m) => m.PurchaseBillPage) },
];
