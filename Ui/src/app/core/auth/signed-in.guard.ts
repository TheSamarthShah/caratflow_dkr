import { inject } from '@angular/core';
import { CanActivateFn, Router } from '@angular/router';
import { SessionService } from './session.service';

/** Screens need a signed-in user; otherwise go home, which shows the sign-in form and comes back after. */
export const signedInGuard: CanActivateFn = (_route, state) =>
  inject(SessionService).signedIn() || inject(Router).createUrlTree(['/'], { queryParams: { next: state.url } });
