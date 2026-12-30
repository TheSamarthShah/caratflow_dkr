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
  /** Scan into the open stock count (D20): OWNER, ADMIN, MANAGER, CASHIER. */
  stockCount: 'stock.count',
  /** Start, close and cancel a count, and see what is missing while it is open: OWNER, ADMIN, MANAGER. */
  stockCountManage: 'stock.countManage',
  /** The list of counts and the results of ended ones: OWNER, ADMIN, MANAGER, AUDITOR. */
  stockCountView: 'stock.countView',
  inventoryMasters: 'inventory.masters',
  puritiesEdit: 'purities.edit',
  salesView: 'sales.view',
  salesBill: 'sales.bill',
  /** Void a posted bill of this branch (D18 "Void"): OWNER, ADMIN, MANAGER, CASHIER. */
  salesVoid: 'sales.void',
  /** Day close (D21): count and close the drawer, small cash entries: OWNER, ADMIN, MANAGER, CASHIER. */
  cashCount: 'cash.count',
  /** Every day with its counts and differences, the print, cash sums of open days: OWNER, ADMIN, MANAGER, AUDITOR. */
  cashView: 'cash.view',
  /** Taken to the bank or by the owner, also at closing: OWNER, ADMIN, MANAGER. */
  cashTakeOut: 'cash.takeOut',
  /** One customer's account, looked up by name or phone (D24): everyone who bills, and AUDITOR. */
  udhaarView: 'udhaar.view',
  /** The list of all who owe, with phone numbers: OWNER, ADMIN, MANAGER, AUDITOR. */
  udhaarList: 'udhaar.list',
  /** Leave the rest of a bill on the customer's account: OWNER, ADMIN, MANAGER, CASHIER. */
  udhaarGive: 'udhaar.give',
  /** Take a customer's money and write a receipt: OWNER, ADMIN, MANAGER, CASHIER. */
  udhaarReceive: 'udhaar.receive',
  /** Correct a receipt, and pay a customer's credit back: OWNER, ADMIN, MANAGER. */
  udhaarCorrect: 'udhaar.correct',
  /** What a customer owed before CaratFlow: OWNER, ADMIN. */
  udhaarOpening: 'udhaar.opening',
  /** Weigh a packet of old gold somebody else took in, blind (D22): OWNER, ADMIN, MANAGER, CASHIER. */
  oldGoldCheck: 'oldGold.check',
  /** The old gold book with its figures and differences: OWNER, ADMIN, MANAGER, AUDITOR. */
  oldGoldView: 'oldGold.view',
  /** Send packets out, record what came back, take one out of the safe: OWNER, ADMIN, MANAGER. */
  oldGoldSend: 'oldGold.send',
  /** Suppliers' bills (D27): enter, cancel, close a line, tag from one: OWNER, ADMIN, MANAGER. */
  purchaseEdit: 'purchase.edit',
  /** Also AUDITOR. Not CASHIER: cost prices. */
  purchaseView: 'purchase.view',
  /** Pay a supplier, print the voucher, take a payment back (D27): OWNER, ADMIN, MANAGER. */
  purchasePay: 'purchase.pay',
  /** Send goods back, take a return back, credit notes and money back (D27): OWNER, ADMIN, MANAGER. */
  purchaseReturn: 'purchase.return',
  /** What the shop owed a supplier before CaratFlow: OWNER, ADMIN. */
  purchaseOpening: 'purchase.opening',
  /** The evening summaries of this branch (D23): OWNER, ADMIN. */
  summaryView: 'summary.view',
  /** Their time, sending and the owner's phone: OWNER. */
  summarySettings: 'summary.settings',
  /** Import the shop's stock from a CSV file, and see past imports (D25): OWNER, ADMIN. */
  stockImport: 'stock.import',
} as const;

/** `typeof Permission[keyof typeof Permission]`: the union of the string values above ('rates.view' | …). */
export type PermissionName = (typeof Permission)[keyof typeof Permission];
