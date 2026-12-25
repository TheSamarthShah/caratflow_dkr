import { inject } from '@angular/core';
import { CanMatchFn } from '@angular/router';
import { PermissionName } from './permissions';
import { SessionService } from './session.service';

/**
 * canMatch runs before the route is chosen: without the permission the router goes on to '**', so a typed address shows
 * "This page doesn't exist". Signed out it does match: signedInGuard (canActivate, later) then asks to sign in first, and
 * the address is matched again after that.
 */
export const permitted = (permission: PermissionName): CanMatchFn => () => {
  const session = inject(SessionService);
  return !session.signedIn() || session.can(permission);
};
