import { CfScreenAccess } from '@cf/ui/templates';
import { Permission, PermissionName } from './permissions';

/**
 * What the signed-in user may do on each JSON screen (CF_SCREEN_ACCESS), from their permissions. Only hides and
 * locks things in the UI; the API refuses the same actions with 403 PERMISSION_DENIED.
 * Screens not listed get no extra limit (reports are read-only anyway).
 */
export function screenAccess(screenId: string, can: (permission: PermissionName) => boolean): CfScreenAccess {
  switch (screenId) {
    case 'party':
      return {
        // AUDITOR / unknown role: no New / Save, so the whole form is read-only.
        actions: can(Permission.partiesEdit) ? undefined : [],
        fields: {
          ...(can(Permission.partiesEditLimits) ? {} : { creditLimitInr: 'read', metalLimitGrams: 'read' }),
          ...(can(Permission.partiesDeactivate) ? {} : { isActive: 'read' }),
        },
      };
    case 'rate':
      return {
        actions: can(Permission.ratesAdd) ? undefined : [],
        fields: can(Permission.ratesAddAllBranches) ? {} : { allBranches: 'read' },
      };
    case 'purity':
      // A wrong touch changes every fine weight: OWNER / ADMIN only. The server also locks touch once a tag uses it.
      return can(Permission.puritiesEdit) ? {} : { actions: [] };
    case 'item-category':
    case 'stone-type':
      return can(Permission.inventoryMasters) ? {} : { actions: [] };
    case 'user':
      // OWNER / ADMIN only (D14). Who may change or reset WHICH user (owners, oneself) only the server knows
      // per record; it refuses with USER_OWNER_ONLY, USER_OWN_ROLE, … and the form shows why.
      return can(Permission.usersManage) ? {} : { actions: [], commands: [] };
    case 'branch':
      // OWNER / ADMIN only: these details go on every tax invoice. The API refuses everyone else, the list included.
      return can(Permission.branchesManage) ? {} : { actions: [] };
    default:
      return {};
  }
}
