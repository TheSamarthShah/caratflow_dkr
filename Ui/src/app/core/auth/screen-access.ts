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
    default:
      return {};
  }
}
