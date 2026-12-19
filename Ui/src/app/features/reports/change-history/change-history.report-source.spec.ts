import { describe, expect, it } from 'vitest';
import { formatIst } from './change-history.report-source';

describe('formatIst', () => {
  it('shows an instant in IST with seconds, whatever the browser time zone', () => {
    // 18:45:07 UTC = 00:15:07 IST on the NEXT calendar day.
    expect(formatIst('2026-03-10T18:45:07Z')).toBe('11/03/2026 00:15:07');
    expect(formatIst('2026-03-10T18:45:07+00:00')).toBe('11/03/2026 00:15:07');
  });

  it('leaves empty values empty', () => {
    expect(formatIst(null)).toBe('');
    expect(formatIst('')).toBe('');
  });
});
