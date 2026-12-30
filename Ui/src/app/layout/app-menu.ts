import { isDevMode } from '@angular/core';
import { Permission, PermissionName } from '../core/auth/permissions';

/** One screen in the menu and on the home page. Texts are message keys. */
export interface AppMenuItem {
  label: string;
  /** One line on the home page card. */
  hint: string;
  /** Material Symbols name. */
  icon: string;
  /** Router link, e.g. '/s/party'. */
  link: string;
  /** Shown only to users with this permission (the API refuses the screen's calls anyway). */
  permission?: PermissionName;
}

export interface AppMenuGroup {
  label: string;
  items: readonly AppMenuItem[];
}

/**
 * Every screen a user can open, in one place: the top bar menu and the home page both read it.
 * JSON screens open at /s/{screenId} (json-screens.providers.ts registers the ids).
 * Developer playgrounds only exist in dev builds (isDevMode()), like their routes.
 */
export const APP_MENU: readonly AppMenuGroup[] = [
  {
    label: 'MENU_GROUP_SALES',
    items: [
      { label: 'BILL_TITLE', hint: 'MENU_BILL_HINT', icon: 'point_of_sale', link: '/sales/bill/new', permission: Permission.salesView },
      { label: 'BILLS_TITLE', hint: 'MENU_BILLS_HINT', icon: 'receipt_long', link: '/sales/bills', permission: Permission.salesView },
      { label: 'ESTIMATES_TITLE', hint: 'MENU_ESTIMATES_HINT', icon: 'request_quote', link: '/sales/estimates', permission: Permission.salesView },
      // Udhaar (D24).
      { label: 'RECEIPT_NEW', hint: 'MENU_RECEIPT_HINT', icon: 'payments', link: '/udhaar/receipt/new', permission: Permission.udhaarReceive },
      { label: 'ACCOUNT_TITLE', hint: 'MENU_ACCOUNT_HINT', icon: 'person', link: '/udhaar/account', permission: Permission.udhaarView },
      { label: 'OWING_TITLE', hint: 'MENU_OWING_CREDIT_HINT', icon: 'account_balance', link: '/udhaar/owing', permission: Permission.udhaarList },
    ],
  },
  {
    label: 'MENU_GROUP_CASH',
    items: [
      { label: 'CASH_CLOSE_TITLE', hint: 'MENU_CASH_CLOSE_HINT', icon: 'payments', link: '/cash/close', permission: Permission.cashCount },
      { label: 'CASH_ENTRIES_TITLE', hint: 'MENU_CASH_ENTRIES_HINT', icon: 'swap_vert', link: '/cash/entries', permission: Permission.cashCount },
      { label: 'CASH_DAYS_TITLE', hint: 'MENU_CASH_DAYS_HINT', icon: 'calendar_month', link: '/cash/days', permission: Permission.cashView },
    ],
  },
  {
    label: 'MENU_GROUP_PURCHASES',
    items: [
      { label: 'PURCHASE_NEW', hint: 'MENU_PURCHASE_NEW_HINT', icon: 'receipt_long', link: '/purchases/new', permission: Permission.purchaseEdit },
      { label: 'PURCHASES_TITLE', hint: 'MENU_PURCHASES_HINT', icon: 'fact_check', link: '/purchases', permission: Permission.purchaseView },
      { label: 'SUPPLIER_DUE_TITLE', hint: 'MENU_SUPPLIER_DUE_HINT', icon: 'calendar_month', link: '/purchases/due', permission: Permission.purchaseView },
      { label: 'SUPPLIER_PAY_TITLE', hint: 'MENU_SUPPLIER_PAY_HINT', icon: 'payments', link: '/purchases/pay', permission: Permission.purchasePay },
      { label: 'SUPPLIER_PAYMENTS_TITLE', hint: 'MENU_SUPPLIER_PAYMENTS_HINT', icon: 'history', link: '/purchases/payments', permission: Permission.purchaseView },
      { label: 'RETURN_TITLE', hint: 'MENU_RETURN_HINT', icon: 'undo', link: '/purchases/return', permission: Permission.purchaseReturn },
      { label: 'RETURNS_TITLE', hint: 'MENU_RETURNS_HINT', icon: 'fact_check', link: '/purchases/returns', permission: Permission.purchaseView },
      { label: 'SUPPLIER_ACCOUNT_TITLE', hint: 'MENU_SUPPLIER_ACCOUNT_HINT', icon: 'account_balance', link: '/purchases/accounts', permission: Permission.purchaseView },
    ],
  },
  {
    label: 'MENU_GROUP_STOCK',
    items: [
      { label: 'STOCK_TITLE', hint: 'MENU_STOCK_HINT', icon: 'inventory_2', link: '/stock', permission: Permission.stockView },
      { label: 'TAG_NEW', hint: 'MENU_TAG_HINT', icon: 'sell', link: '/stock/tag/new', permission: Permission.stockEdit },
      { label: 'COUNT_MENU', hint: 'MENU_COUNT_HINT', icon: 'barcode_scanner', link: '/stock/count', permission: Permission.stockCount },
      { label: 'COUNTS_TITLE', hint: 'MENU_COUNTS_HINT', icon: 'fact_check', link: '/stock/counts', permission: Permission.stockCountView },
      // Old gold (D22).
      { label: 'OLD_GOLD_WEIGH_TITLE', hint: 'MENU_OLD_GOLD_WEIGH_HINT', icon: 'scale', link: '/old-gold/weigh', permission: Permission.oldGoldCheck },
      { label: 'OLD_GOLD_TITLE', hint: 'MENU_OLD_GOLD_HINT', icon: 'verified', link: '/old-gold', permission: Permission.oldGoldView },
      { label: 'OLD_GOLD_SEND_TITLE', hint: 'MENU_OLD_GOLD_SEND_HINT', icon: 'swap_vert', link: '/old-gold/send', permission: Permission.oldGoldSend },
      { label: 'OLD_GOLD_BATCHES_TITLE', hint: 'MENU_OLD_GOLD_BATCHES_HINT', icon: 'history', link: '/old-gold/batches', permission: Permission.oldGoldView },
      { label: 'IMPORT_TITLE', hint: 'MENU_IMPORT_HINT', icon: 'table_chart', link: '/stock/import', permission: Permission.stockImport },
    ],
  },
  {
    label: 'MENU_GROUP_REPORTS',
    items: [
      { label: 'SUMMARY_TITLE', hint: 'MENU_SUMMARY_HINT', icon: 'bar_chart', link: '/summary', permission: Permission.summaryView },
      { label: 'RATE_HISTORY_TITLE', hint: 'MENU_RATE_HISTORY_HINT', icon: 'query_stats', link: '/s/rate-history' },
      { label: 'CHANGE_HISTORY_TITLE', hint: 'MENU_CHANGE_HISTORY_HINT', icon: 'history', link: '/s/change-history', permission: Permission.auditView },
    ],
  },
  {
    label: 'MENU_GROUP_MASTERS',
    items: [
      { label: 'PARTY_TITLE', hint: 'MENU_PARTY_HINT', icon: 'groups', link: '/s/party' },
      { label: 'RATE_TITLE', hint: 'MENU_RATE_HINT', icon: 'currency_rupee', link: '/s/rate' },
      { label: 'PURITY_TITLE', hint: 'MENU_PURITY_HINT', icon: 'verified', link: '/s/purity' },
      { label: 'CATEGORY_TITLE', hint: 'MENU_CATEGORY_HINT', icon: 'category', link: '/s/item-category' },
      { label: 'STONE_TYPE_TITLE', hint: 'MENU_STONE_TYPE_HINT', icon: 'diamond', link: '/s/stone-type' },
    ],
  },
  {
    label: 'MENU_GROUP_SETUP',
    items: [
      { label: 'USER_TITLE', hint: 'MENU_USER_HINT', icon: 'badge', link: '/s/user', permission: Permission.usersManage },
      { label: 'BRANCH_TITLE', hint: 'MENU_BRANCH_HINT', icon: 'storefront', link: '/s/branch', permission: Permission.branchesManage },
      { label: 'SUMMARY_SETTINGS_TITLE', hint: 'MENU_SUMMARY_SETTINGS_HINT', icon: 'edit', link: '/summary/settings', permission: Permission.summarySettings },
      { label: 'LABEL_SETUP_TITLE', hint: 'MENU_LABEL_SETUP_HINT', icon: 'print', link: '/stock/label-setup', permission: Permission.stockEdit },
    ],
  },
  ...(isDevMode()
    ? [{
        label: 'MENU_GROUP_DEV',
        items: [
          { label: 'MENU_DEV_FORM', hint: 'MENU_DEV_FORM_HINT', icon: 'receipt_long', link: '/dev/form-playground' },
          { label: 'MENU_DEV_GRID', hint: 'MENU_DEV_GRID_HINT', icon: 'table_chart', link: '/dev/grid-playground' },
          { label: 'MENU_DEV_TAG', hint: 'MENU_DEV_TAG_HINT', icon: 'sell', link: '/dev/tag-playground' },
        ],
      }]
    : []),
];

/** The menu this user may open: items they lack the permission for, and groups left empty, are dropped. */
export function menuFor(can: (permission: PermissionName) => boolean): AppMenuGroup[] {
  return APP_MENU
    .map((group) => ({ ...group, items: group.items.filter((item) => !item.permission || can(item.permission)) }))
    .filter((group) => group.items.length > 0);
}

/** One search hit: the screen and the group it belongs to (shown beside it in the flat result list). */
export interface AppMenuHit {
  item: AppMenuItem;
  group: string;
}

/**
 * The menu search: every screen whose label or hint contains the text (case ignored), as one flat list.
 * Labels that START with the text come first; within each rank the APP_MENU order is kept.
 * `resolve` turns a message key into the text the user reads, so the search works in every language.
 * An empty text returns null: the panel then shows the groups as columns.
 */
export function searchMenu(
  groups: readonly AppMenuGroup[], text: string, resolve: (code: string) => string, english?: (code: string) => string,
): AppMenuHit[] | null {
  const needle = text.trim().toLocaleLowerCase();
  if (!needle) return null;
  // Hindi or Gujarati screen: the English names match too, so "bill" typed on an English keyboard still finds बिल.
  const names = (code: string) => [...new Set([resolve(code), english?.(code) ?? ''])].filter(Boolean).map((t) => t.toLocaleLowerCase());
  const starts: AppMenuHit[] = [];
  const contains: AppMenuHit[] = [];
  for (const group of groups) {
    for (const item of group.items) {
      const labels = names(item.label);
      if (labels.some((l) => l.startsWith(needle))) starts.push({ item, group: group.label });
      else if (labels.some((l) => l.includes(needle)) || names(item.hint).some((h) => h.includes(needle))) contains.push({ item, group: group.label });
    }
  }
  return [...starts, ...contains];
}
