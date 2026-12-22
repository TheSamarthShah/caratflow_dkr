import { describe, expect, it } from 'vitest';
import { branchScopeFromToken } from './branch-scope';
import { draftScopeFromToken } from './draft-scope';

const token = (claims: object) => `h.${btoa(JSON.stringify(claims)).replace(/\+/g, '-').replace(/\//g, '_').replace(/=+$/, '')}.s`;

describe('draftScopeFromToken', () => {
  it('is client + user from the token claims', () => {
    expect(draftScopeFromToken(token({ cid: '3', uid: 'cla-cashier', bid: '1' }))).toBe('3:cla-cashier');
  });

  it('is null (drafts off) without a token or for a broken one', () => {
    expect(draftScopeFromToken(null)).toBeNull();
    expect(draftScopeFromToken('not-a-jwt')).toBeNull();
    expect(draftScopeFromToken('a.%%%.b')).toBeNull();
    expect(draftScopeFromToken(token({ cid: '3' }))).toBeNull();
  });
});

describe('branchScopeFromToken', () => {
  it('is client + user + branch, and null without all three', () => {
    expect(branchScopeFromToken(token({ cid: '3', uid: 'cla-cashier', bid: '1' }))).toBe('3:cla-cashier:1');
    expect(branchScopeFromToken(token({ cid: '3', uid: 'cla-cashier' }))).toBeNull();
    expect(branchScopeFromToken(null)).toBeNull();
    expect(branchScopeFromToken('not-a-jwt')).toBeNull();
  });
});
