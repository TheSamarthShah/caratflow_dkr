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
    label: 'MENU_GROUP_MASTERS',
    items: [
      { label: 'PARTY_TITLE', hint: 'MENU_PARTY_HINT', icon: 'groups', link: '/s/party' },
      { label: 'RATE_TITLE', hint: 'MENU_RATE_HINT', icon: 'currency_rupee', link: '/s/rate' },
      { label: 'USER_TITLE', hint: 'MENU_USER_HINT', icon: 'badge', link: '/s/user', permission: Permission.usersManage },
      { label: 'BRANCH_TITLE', hint: 'MENU_BRANCH_HINT', icon: 'storefront', link: '/s/branch', permission: Permission.branchesManage },
      { label: 'PURITY_TITLE', hint: 'MENU_PURITY_HINT', icon: 'verified', link: '/s/purity' },
      { label: 'CATEGORY_TITLE', hint: 'MENU_CATEGORY_HINT', icon: 'category', link: '/s/item-category' },
      { label: 'STONE_TYPE_TITLE', hint: 'MENU_STONE_TYPE_HINT', icon: 'diamond', link: '/s/stone-type' },
    ],
  },
  {
    label: 'MENU_GROUP_SALES',
    items: [
      { label: 'BILL_TITLE', hint: 'MENU_BILL_HINT', icon: 'point_of_sale', link: '/sales/bill/new', permission: Permission.salesView },
      { label: 'BILLS_TITLE', hint: 'MENU_BILLS_HINT', icon: 'receipt_long', link: '/sales/bills', permission: Permission.salesView },
    ],
  },
  {
    label: 'MENU_GROUP_STOCK',
    items: [
      { label: 'STOCK_TITLE', hint: 'MENU_STOCK_HINT', icon: 'inventory_2', link: '/stock', permission: Permission.stockView },
      { label: 'TAG_NEW', hint: 'MENU_TAG_HINT', icon: 'sell', link: '/stock/tag/new', permission: Permission.stockEdit },
    ],
  },
  {
    label: 'MENU_GROUP_REPORTS',
    items: [
      { label: 'RATE_HISTORY_TITLE', hint: 'MENU_RATE_HISTORY_HINT', icon: 'query_stats', link: '/s/rate-history' },
      { label: 'CHANGE_HISTORY_TITLE', hint: 'MENU_CHANGE_HISTORY_HINT', icon: 'history', link: '/s/change-history', permission: Permission.auditView },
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
