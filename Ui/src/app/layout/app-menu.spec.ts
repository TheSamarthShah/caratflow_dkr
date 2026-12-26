import { describe, expect, it } from 'vitest';
import { Permission } from '../core/auth/permissions';
import { APP_MENU, AppMenuGroup, menuFor, searchMenu } from './app-menu';

const groups: AppMenuGroup[] = [
  {
    label: 'G_MASTERS',
    items: [
      { label: 'PARTY', hint: 'PARTY_HINT', icon: 'x', link: '/party' },
      { label: 'RATE', hint: 'RATE_HINT', icon: 'x', link: '/rate' },
    ],
  },
  {
    label: 'G_REPORTS',
    items: [{ label: 'RATE_HISTORY', hint: 'RATE_HISTORY_HINT', icon: 'x', link: '/rate-history' }],
  },
];
const texts: Record<string, string> = {
  PARTY: 'Parties', PARTY_HINT: 'Customers, suppliers, karigars',
  RATE: 'Rates', RATE_HINT: "Today's buy and sell rates",
  RATE_HISTORY: 'Rate history', RATE_HISTORY_HINT: 'Past rates of one purity',
};
const resolve = (code: string) => texts[code] ?? code;
const links = (text: string) => searchMenu(groups, text, resolve)?.map((h) => h.item.link);

describe('searchMenu', () => {
  it('returns null for an empty box (the panel shows columns)', () => {
    expect(searchMenu(groups, '  ', resolve)).toBeNull();
  });

  it('matches label or hint, case ignored, labels that start with the text first', () => {
    expect(links('RA')).toEqual(['/rate', '/rate-history']);
    expect(links('rate h')).toEqual(['/rate-history']);
    expect(links('karigar')).toEqual(['/party']); // only in the hint
    expect(links('his')).toEqual(['/rate-history']); // inside the label, not at its start
    expect(links('history')).toEqual(['/rate-history']);
    expect(links('xyz')).toEqual([]);
  });

  it('keeps the group of each hit', () => {
    expect(searchMenu(groups, 'rate history', resolve)).toEqual([{ item: groups[1].items[0], group: 'G_REPORTS' }]);
  });
});

describe('menuFor', () => {
  it('drops screens the user lacks the permission for, and groups left empty', () => {
    const menu = menuFor(() => false);
    const all = menu.flatMap((g) => g.items.map((i) => i.link));
    expect(all).not.toContain('/s/user');
    expect(all).not.toContain('/sales/bill/new');
    expect(menu.map((g) => g.label)).not.toContain('MENU_GROUP_SETUP'); // only Users and Branches, both hidden
    expect(menuFor((p) => p === Permission.usersManage).find((g) => g.label === 'MENU_GROUP_SETUP')!.items.map((i) => i.link))
      .toEqual(['/s/user']);
  });

  it('orders the groups Sales, Cash, Purchases, Stock, Reports, Masters, Setup (then Developer in dev builds)', () => {
    expect(APP_MENU.map((g) => g.label).slice(0, 7))
      .toEqual(['MENU_GROUP_SALES', 'MENU_GROUP_CASH', 'MENU_GROUP_PURCHASES', 'MENU_GROUP_STOCK', 'MENU_GROUP_REPORTS', 'MENU_GROUP_MASTERS', 'MENU_GROUP_SETUP']);
  });
});

describe('searchMenu on a Hindi or Gujarati screen', () => {
  const hindi: Record<string, string> = { PARTY: 'पार्टी', PARTY_HINT: 'ग्राहक, सप्लायर', RATE: 'रोज़ के भाव', RATE_HINT: 'आज के भाव', RATE_HISTORY: 'पुराने भाव', RATE_HISTORY_HINT: 'एक शुद्धता' };
  const hi = (code: string) => hindi[code] ?? code;

  it('finds a screen by its Hindi name, typed with a Hindi keyboard', () => {
    expect(searchMenu(groups, 'पार्', hi, resolve)?.map((h) => h.item.link)).toEqual(['/party']);
  });

  it('also by its English name, typed with an English keyboard', () => {
    expect(searchMenu(groups, 'part', hi, resolve)?.map((h) => h.item.link)).toEqual(['/party']);
    expect(searchMenu(groups, 'rate h', hi, resolve)?.map((h) => h.item.link)).toEqual(['/rate-history']);
  });
});
