import { CfValidator } from '@cf/ui/core';

/** Hallmark Unique ID: 6 characters, A–Z and 0–9. Typing is cleaned as you go (uppercase, no spaces or dashes). */
export const HUID_LENGTH = 6;
export const HUID_PATTERN = /^[A-Z0-9]{6}$/;

export function cleanHuid(text: string): string {
  return text.toUpperCase().replace(/[^A-Z0-9]/g, '').slice(0, HUID_LENGTH);
}

/*
 * Kept apart from the editor: cf-ui.providers imports the validator eagerly, and importing it from
 * huid-editor.ts would pull the (lazy) editor component into the initial bundle.
 */

/** Named validator 'huid'. Empty is fine here: "required" is a separate rule (see the tag entity's Rule). */
export const huidValidator: CfValidator = (value) => {
  if (value === null || value === undefined || value === '') return null;
  return HUID_PATTERN.test(String(value)) ? null : { code: 'HUID_INVALID' };
};
