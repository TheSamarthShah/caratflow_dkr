import { claimsOf } from './draft-scope';

/**
 * `{clientId}:{userId}:{branchId}`: for screen state that shows one branch's data (the posted bills list). A user
 * who signs in at another branch must not get back the previous branch's filters and rows. null = signed out.
 * Its own file so that only the lazy screens using it carry it, not the initial bundle.
 */
export function branchScopeFromToken(token: string | null): string | null {
  const claims = claimsOf(token);
  return claims?.cid && claims.uid && claims.bid ? `${String(claims.cid)}:${String(claims.uid)}:${String(claims.bid)}` : null;
}
