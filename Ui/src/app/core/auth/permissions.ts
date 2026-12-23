/**
 * Permission names, as the API sends them in the session (sign-in, refresh, session/me). Mirrors
 * `Common/Security/Permissions.cs`. The UI only HIDES what is not allowed; the server refuses it on its own.
 */
export const Permission = {
  ratesView: 'rates.view',
  ratesAdd: 'rates.add',
  ratesAddAllBranches: 'rates.addAllBranches',
  partiesView: 'parties.view',
  partiesEdit: 'parties.edit',
  partiesEditLimits: 'parties.editLimits',
  partiesDeactivate: 'parties.deactivate',
  documentsVoid: 'documents.void',
  usersManage: 'users.manage',
  branchesManage: 'branches.manage',
  auditView: 'audit.view',
  stockView: 'stock.view',
  stockEdit: 'stock.edit',
  stockMove: 'stock.move',
  stockViewCost: 'stock.viewCost',
  inventoryMasters: 'inventory.masters',
  puritiesEdit: 'purities.edit',
  salesView: 'sales.view',
  salesBill: 'sales.bill',
  /** Void a posted bill of this branch (D18 "Void"): OWNER, ADMIN, MANAGER, CASHIER. */
  salesVoid: 'sales.void',
} as const;

/** `typeof Permission[keyof typeof Permission]`: the union of the string values above ('rates.view' | …). */
export type PermissionName = (typeof Permission)[keyof typeof Permission];
