import { describe, expect, it } from 'vitest';
import { Permission, PermissionName } from './permissions';
import { screenAccess } from './screen-access';

/** The permission sets the API sends per role (RolePermissions.cs). */
const ROLE: Record<string, PermissionName[]> = {
  OWNER: Object.values(Permission),
  MANAGER: [Permission.ratesView, Permission.ratesAdd, Permission.partiesView, Permission.partiesEdit,
    Permission.partiesEditLimits, Permission.partiesDeactivate, Permission.stockView, Permission.stockEdit,
    Permission.stockMove, Permission.stockViewCost, Permission.inventoryMasters],
  CASHIER: [Permission.ratesView, Permission.partiesView, Permission.partiesEdit, Permission.stockView],
  AUDITOR: [Permission.ratesView, Permission.partiesView, Permission.auditView, Permission.stockView, Permission.stockViewCost],
};
const access = (screen: string, role: string) => screenAccess(screen, (p) => ROLE[role].includes(p));

describe('screenAccess', () => {
  it('party: a cashier edits but limits and Active stay read-only; an auditor gets no actions', () => {
    expect(access('party', 'OWNER')).toEqual({ actions: undefined, fields: {} });
    expect(access('party', 'CASHIER')).toEqual({
      actions: undefined,
      fields: { creditLimitInr: 'read', metalLimitGrams: 'read', isActive: 'read' },
    });
    expect(access('party', 'AUDITOR').actions).toEqual([]);
  });

  it('rate: a manager adds for this branch only; a cashier adds nothing', () => {
    expect(access('rate', 'OWNER')).toEqual({ actions: undefined, fields: {} });
    expect(access('rate', 'MANAGER')).toEqual({ actions: undefined, fields: { allBranches: 'read' } });
    expect(access('rate', 'CASHIER').actions).toEqual([]);
  });

  it('user: only users.manage (owner, admin) gets actions and the reset command', () => {
    expect(access('user', 'OWNER')).toEqual({});
    expect(access('user', 'MANAGER')).toEqual({ actions: [], commands: [] });
  });

  it('other screens get no extra limit', () => {
    expect(access('rate-history', 'AUDITOR')).toEqual({});
  });
});

describe('screenAccess: stock masters', () => {
  it('purity: only OWNER / ADMIN save (a manager reads it)', () => {
    expect(access('purity', 'OWNER')).toEqual({});
    expect(access('purity', 'MANAGER')).toEqual({ actions: [] });
  });

  it('item categories and stone types: OWNER, ADMIN, MANAGER save; a cashier reads', () => {
    for (const screen of ['item-category', 'stone-type']) {
      expect(access(screen, 'MANAGER')).toEqual({});
      expect(access(screen, 'CASHIER')).toEqual({ actions: [] });
    }
  });
});
