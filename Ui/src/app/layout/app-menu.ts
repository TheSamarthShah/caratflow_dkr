import { isDevMode } from '@angular/core';

/** One screen in the menu and on the home page. Texts are message keys. */
export interface AppMenuItem {
  label: string;
  /** One line on the home page card. */
  hint: string;
  /** Material Symbols name. */
  icon: string;
  /** Router link, e.g. '/s/party'. */
  link: string;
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
    ],
  },
  {
    label: 'MENU_GROUP_REPORTS',
    items: [{ label: 'RATE_HISTORY_TITLE', hint: 'MENU_RATE_HISTORY_HINT', icon: 'query_stats', link: '/s/rate-history' }],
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
