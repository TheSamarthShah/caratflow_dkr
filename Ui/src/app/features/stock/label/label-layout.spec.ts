import { describe, expect, it } from 'vitest';
import { Dpi, drawLabel, drawTestLabel, LabelFormat, LabelText, moduleDots, PrinterSetup, TagLabel, textWidth } from './label-layout';

const preset = (preset: string, widthMm: number, heightMm: number, part: number): LabelFormat => ({
  preset, widthMm, heightMm, gapMm: 3, part1: { x: 0, y: 0, w: part, h: heightMm }, part2: { x: part, y: 0, w: part, h: heightMm }, part2Turned: false,
});
// The same three as C# LabelPresets.
export const PRESETS = [preset('100X15', 100, 15, 30), preset('81X12', 81, 12, 27.5), preset('66X10', 66, 10, 20)];
const LABEL: TagLabel = { tagId: 1, tagNo: 'RG00042', purityCode: 'AU916', grossWt: 12.345, stoneWt: 0.25, netWt: 12.095, huids: ['ABC123'], copyNo: 1 };
const at = (dpi: Dpi, shiftXMm = 0, shiftYMm = 0): PrinterSetup => ({ dpi, shiftXMm, shiftYMm });
const texts = (list: readonly LabelText[]) => list.map((t) => t.text);

describe('label layout', () => {
  it('has tag number, purity and HUID beside the code, shop and weights on the other part', () => {
    const d = drawLabel(LABEL, PRESETS[1], 'SHREE JEWELLERS', at(203));
    expect(texts(d.part1.texts)).toEqual(['RG00042', 'AU916', 'HUID ABC123']);
    expect(texts(d.part2.texts)).toEqual(['SHREE JEWELLERS', 'G 12.345', 'N 12.095', 'S 0.250']);
    expect(d.ruler).toBeNull();
  });

  it('leaves out the HUID and the stone line when there are none, and counts more HUIDs', () => {
    const d = drawLabel({ ...LABEL, huids: [], stoneWt: 0 }, PRESETS[1], 'S', at(203));
    expect(texts(d.part1.texts)).toEqual(['RG00042', 'AU916']);
    expect(texts(d.part2.texts)).toEqual(['S', 'G 12.345', 'N 12.095']);
    expect(texts(drawLabel({ ...LABEL, huids: ['A1B2C3', 'X', 'Y'] }, PRESETS[1], 'S', at(203)).part1.texts)).toContain('HUID A1B2C3 +2');
  });

  it('drops the shop name on the smallest label only when there is a stone weight', () => {
    expect(texts(drawLabel(LABEL, PRESETS[2], 'SHREE', at(203)).part2.texts)).toEqual(['G 12.345', 'N 12.095', 'S 0.250']);
    expect(texts(drawLabel({ ...LABEL, stoneWt: 0 }, PRESETS[2], 'SHREE', at(203)).part2.texts)[0]).toBe('SHREE');
  });

  it('never shows a cost or a price, whatever else the data carries', () => {
    const extra = { ...LABEL, costAmount: 98765, makingValue: 4321, supplierName: 'Karat Supplier', rate: 7777 };
    const all = JSON.stringify(PRESETS.map((p) => drawLabel(extra, p, 'SHREE', at(203))).map((d) => [...d.part1.texts, ...d.part2.texts]));
    for (const secret of ['98765', '98,765', '4321', '4,321', '7777', '7,777', 'Karat']) expect(all).not.toContain(secret);
  });

  it('makes every module a whole number of dots, at least 0.25 mm, on whole dots', () => {
    expect(PRESETS.map((p) => moduleDots(p.part1, 203))).toEqual([3, 3, 2]);
    expect(PRESETS.map((p) => moduleDots(p.part1, 300))).toEqual([5, 4, 3]);
    for (const p of PRESETS) for (const dpi of [203, 300] as const) {
      const d = drawLabel(LABEL, p, 'S', at(dpi, 0.33, -0.21));
      for (const n of [...d.code.matchAll(/-?\d+(\.\d+)?/g)]) expect(Number.isInteger(Number(n[0]))).toBe(true);
      expect([d.shiftX, d.shiftY].every(Number.isInteger)).toBe(true);
    }
  });

  it.each(PRESETS.map((p) => [p.preset, p] as const))('keeps the longest tag number and large weights inside their parts: %s', (_, p) => {
    for (const dpi of [203, 300] as const) {
      const long: TagLabel = { ...LABEL, tagNo: 'ABCDEF00000000000042', purityCode: 'AU916-HALLMARK-22-KT', grossWt: 12345.678, netWt: 12345.428, huids: ['MWMWMW', 'B'] };
      const d = drawLabel(long, p, 'MAHALAXMI JEWELLERS AND C', at(dpi));
      // The code with its white border stays inside part 1.
      const quiet = 4 * d.moduleDots;
      expect(d.codeBox.x - quiet).toBeGreaterThanOrEqual(d.part1.box.x);
      expect(d.codeBox.y).toBeGreaterThan(d.part1.box.y);
      expect(d.codeBox.y + d.codeBox.h).toBeLessThan(d.part1.box.y + d.part1.box.h);
      for (const { box, texts: list } of [d.part1, d.part2]) for (const t of list) {
        const end = t.x + (t.squeeze ?? textWidth(t.text, t.size, t.bold));
        expect(end, t.text).toBeLessThanOrEqual(box.x + box.w);
        expect(t.y - t.size * 0.75, t.text).toBeGreaterThanOrEqual(box.y);
        expect(t.y + t.size * 0.22, t.text).toBeLessThanOrEqual(box.y + box.h);
      }
      for (const t of d.part1.texts) expect(t.x).toBeGreaterThanOrEqual(d.codeBox.x + d.codeBox.w);
    }
  });

  it('turns part 2 around its own middle', () => {
    expect(drawLabel(LABEL, { ...PRESETS[1], part2Turned: true }, 'S', at(203)).part2.turn).toBe('rotate(180 330 48)');
  });

  it('the test label carries no piece\'s number and has a ruler', () => {
    const d = drawTestLabel(PRESETS[1], at(203, 0.5));
    expect(texts(d.part1.texts)).toEqual(['TEST', '203 dpi']);
    expect(d.ruler!.numbers.map((n) => n.text)).toEqual(['20', '30', '40', '50', '60', '70']);
    expect(d.shiftX).toBe(4);
  });
});
