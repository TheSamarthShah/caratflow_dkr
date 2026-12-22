/**
 * Draft scope for @cf/ui/templates (CF_DRAFT_SCOPE): `{clientId}:{userId}` from the signed-in token, so
 * a browser draft belongs to ONE person of ONE client. Two cashiers sharing a counter PC never see each
 * other's unsaved work. No token (or an unreadable one) → null → drafts are off.
 *
 * The payload is only DECODED here, not verified: it names a localStorage bucket, it grants nothing.
 * The server verifies the token on every request.
 */
export function draftScopeFromToken(token: string | null): string | null {
  const claims = claimsOf(token);
  return claims?.cid && claims.uid ? `${String(claims.cid)}:${String(claims.uid)}` : null;
}

/** The token's claims, decoded (not verified). null for no token or a broken one. */
export function claimsOf(token: string | null): { cid?: unknown; uid?: unknown; bid?: unknown } | null {
  if (!token) return null;
  try {
    const payload = token.split('.')[1];
    if (!payload) return null;
    // JWT uses base64url: '-' and '_' instead of '+' and '/', and no padding.
    const json = atob(payload.replace(/-/g, '+').replace(/_/g, '/').padEnd(Math.ceil(payload.length / 4) * 4, '='));
    return JSON.parse(json) as { cid?: unknown; uid?: unknown; bid?: unknown };
  } catch {
    return null;
  }
}
