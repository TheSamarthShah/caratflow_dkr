import { Routes } from '@angular/router';
import { Permission } from '../../core/auth/permissions';
import { permitted } from '../../core/auth/permitted.guard';
import type { PurchaseEntry } from './entry/entry';
import type { SupplierPay } from './pay/pay';

/** Suppliers' bills and payments (D27). As on the udhaar pages, an address the role may not use doesn't match: "This page doesn't exist". */
export const PURCHASE_ROUTES: Routes = [
  {
    path: 'new', title: 'PURCHASE_NEW', canMatch: [permitted(Permission.purchaseEdit)],
    loadComponent: () => import('./entry/entry').then((m) => m.PurchaseEntry), canDeactivate: [(screen: PurchaseEntry | null) => screen?.mayLeave() ?? true],
  },
  {
    path: 'pay', title: 'SUPPLIER_PAY_TITLE', canMatch: [permitted(Permission.purchasePay)],
    loadComponent: () => import('./pay/pay').then((m) => m.SupplierPay), canDeactivate: [(screen: SupplierPay | null) => screen?.mayLeave() ?? true],
  },
  { path: 'due', title: 'SUPPLIER_DUE_TITLE', canMatch: [permitted(Permission.purchaseView)], loadComponent: () => import('./due/due').then((m) => m.SupplierDue) },
  { path: 'payments', title: 'SUPPLIER_PAYMENTS_TITLE', canMatch: [permitted(Permission.purchaseView)], loadComponent: () => import('./payments/payments').then((m) => m.SupplierPayments) },
  { path: 'payments/:id', title: 'SUPPLIER_PAYMENT_TITLE', canMatch: [permitted(Permission.purchaseView)], loadComponent: () => import('./payment/payment').then((m) => m.SupplierPaymentView) },
  { path: 'accounts', title: 'SUPPLIER_ACCOUNT_TITLE', canMatch: [permitted(Permission.purchaseView)], loadComponent: () => import('./account/account').then((m) => m.SupplierAccountPage) },
  { path: 'accounts/:id', title: 'SUPPLIER_ACCOUNT_TITLE', canMatch: [permitted(Permission.purchaseView)], loadComponent: () => import('./account/account').then((m) => m.SupplierAccountPage) },
  { path: '', pathMatch: 'full', title: 'PURCHASES_TITLE', canMatch: [permitted(Permission.purchaseView)], loadComponent: () => import('./bills/bills').then((m) => m.PurchaseBills) },
  { path: ':id', title: 'PURCHASE_TITLE', canMatch: [permitted(Permission.purchaseView)], loadComponent: () => import('./bill/bill').then((m) => m.PurchaseBillPage) },
];
