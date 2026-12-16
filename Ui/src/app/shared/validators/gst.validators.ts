import { CfValidator } from '@cf/ui/core';

/**
 * GST identifiers, checked as the user types so a wrong GSTIN never reaches a bill. The server checks
 * them again (it is the source of truth) and derives the state code from the GSTIN.
 * Empty is fine: "required" is a separate rule.
 */

/** 2-digit state code, 10-character PAN, entity number, 'Z', check character. */
export const GSTIN_PATTERN = /^[0-9]{2}[A-Z]{5}[0-9]{4}[A-Z][1-9A-Z]Z[0-9A-Z]$/;
export const PAN_PATTERN = /^[A-Z]{5}[0-9]{4}[A-Z]$/;

const isEmpty = (v: unknown) => v === null || v === undefined || v === '';

export const gstinValidator: CfValidator = (value) =>
  isEmpty(value) || GSTIN_PATTERN.test(String(value).trim().toUpperCase()) ? null : { code: 'GSTIN_INVALID' };

export const panValidator: CfValidator = (value) =>
  isEmpty(value) || PAN_PATTERN.test(String(value).trim().toUpperCase()) ? null : { code: 'PAN_INVALID' };
