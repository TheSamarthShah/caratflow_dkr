/**
 * Exact decimals for the test's OWN expected amounts, so a bill is checked against maths the test did itself, not
 * against the app's answer. Values are BigInt millionths (6 decimals: enough for weight × rate per gram × percent).
 * Rounding is half away from zero, each line first, then the sum of the rounded lines (AGENTS.md, D5, D18).
 */
const SCALE = 1_000_000n;

export type Dec = bigint;

export function dec(text: string | number): Dec {
  const s = String(text).trim();
  const m = /^(-?)(\d+)(?:\.(\d{1,6}))?$/.exec(s);
  if (!m) throw new Error(`not a decimal: ${s}`);
  const frac = (m[3] ?? '').padEnd(6, '0');
  const v = BigInt(m[2]) * SCALE + BigInt(frac);
  return m[1] ? -v : v;
}

export const mul = (a: Dec, b: Dec): Dec => roundRaw(a * b, SCALE); // exact up to the 6th decimal for our inputs
export const add = (...xs: Dec[]): Dec => xs.reduce((s, x) => s + x, 0n);
export const sub = (a: Dec, b: Dec): Dec => a - b;

/** Division of a scaled product by `by`, half away from zero. */
function roundRaw(v: bigint, by: bigint): bigint {
  const q = v / by;
  const r = v % by;
  if (r === 0n) return q;
  const twice = (r < 0n ? -r : r) * 2n;
  if (twice >= by) return v < 0n ? q - 1n : q + 1n;
  return q;
}

/** Rounds to n decimals (0..6), half away from zero. */
export function round(v: Dec, n: number): Dec {
  const unit = 10n ** BigInt(6 - n);
  return roundRaw(v, unit) * unit;
}

/** "12,34,567.89": en-IN grouping, as the app shows money. */
export function inr(v: Dec, decimals = 2): string {
  const neg = v < 0n;
  const r = round(neg ? -v : v, decimals);
  const whole = r / SCALE;
  const frac = (r % SCALE).toString().padStart(6, '0').slice(0, decimals);
  const digits = whole.toString();
  const last3 = digits.slice(-3);
  const rest = digits.slice(0, -3).replace(/\B(?=(\d{2})+(?!\d))/g, ',');
  return `${neg ? '-' : ''}${rest ? `${rest},` : ''}${last3}${decimals ? `.${frac}` : ''}`;
}

/** "₹39,311.00" or "39,311.00" → Dec. */
export function parseInr(text: string): Dec {
  const clean = text.replace(/[₹,\s]/g, '').replace('−', '-');
  return dec(clean);
}

export interface PieceForPrice { gross: string; makingPerGram: string }

/**
 * Net payable of a bill of plain pieces (no stones, no discount, no old gold), same-state sale: per line
 * metal = round(net × rate, 2), making = round(net × making/g, 2) (v1-assumed: on net weight), CGST and SGST each
 * round(taxable × 1.5 / 100, 2); header = sum of the lines; net payable = invoice total rounded to the rupee.
 */
export function expectedBill(pieces: PieceForPrice[], ratePerGram: string) {
  const rate = dec(ratePerGram);
  const lines = pieces.map((p) => {
    const net = dec(p.gross);
    const metal = round(mul(net, rate), 2);
    const making = round(mul(net, dec(p.makingPerGram)), 2);
    const taxable = add(metal, making);
    const cgst = round(mul(taxable, dec('0.015')), 2);
    const sgst = round(mul(taxable, dec('0.015')), 2);
    return { taxable, cgst, sgst, total: add(taxable, cgst, sgst) };
  });
  const taxable = add(...lines.map((l) => l.taxable));
  const cgst = add(...lines.map((l) => l.cgst));
  const sgst = add(...lines.map((l) => l.sgst));
  const invoice = add(taxable, cgst, sgst);
  const net = round(invoice, 0);
  return { taxable, cgst, sgst, invoice, net, roundOff: sub(net, invoice) };
}
