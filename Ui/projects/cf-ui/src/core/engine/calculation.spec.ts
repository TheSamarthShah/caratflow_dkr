import { describe, expect, it } from 'vitest';
import { FieldDef } from '../models/field';
import { applyCalculations, buildCalculationGraph, CalculationGraphError } from './calculation-graph';
import { compileFormula, evaluateFormula, FormulaError } from './formula';

const num = (name: string, extra: Partial<FieldDef> = {}): FieldDef => ({
  name,
  label: name,
  type: 'number',
  ...extra,
});

describe('formula compiler', () => {
  it('respects precedence and parentheses', () => {
    expect(evaluateFormula(compileFormula('2 + 3 * 4'), {})!.toString()).toBe('14');
    expect(evaluateFormula(compileFormula('(2 + 3) * 4'), {})!.toString()).toBe('20');
    expect(evaluateFormula(compileFormula('-a + 10'), { a: 4 })!.toString()).toBe('6');
  });

  it('supports min/max/abs/round', () => {
    const f = compileFormula('round(max(a, b) - abs(c), 2)');
    expect(evaluateFormula(f, { a: 1, b: 5.555, c: -1 })!.toString()).toBe('4.56');
  });

  it('collects references for the dependency graph', () => {
    expect(compileFormula('netWt * touchPercent / 100').refs).toEqual(['netWt', 'touchPercent']);
  });

  it('rejects anything that is not arithmetic (no eval injection)', () => {
    expect(() => compileFormula('alert(1)')).toThrow(FormulaError);
    expect(() => compileFormula('a; b')).toThrow(FormulaError);
    expect(() => compileFormula('a +')).toThrow(FormulaError);
    expect(() => compileFormula('round(a, b)')).toThrow(/literal/);
  });

  it('empty policy: all empty → null, some empty → treated as 0', () => {
    const f = compileFormula('grossWt - stoneWt');
    expect(evaluateFormula(f, {})).toBeNull();
    expect(evaluateFormula(f, { grossWt: 10.5 })!.toString()).toBe('10.5');
    expect(evaluateFormula(f, { grossWt: 'x' })).toBeNull();
  });
});

describe('calculation graph', () => {
  const fields: FieldDef[] = [
    num('fineWt', { formula: 'netWt * touchPercent / 100', scale: 3 }),
    num('netWt', { formula: 'grossWt - stoneWt', scale: 3 }),
    num('grossWt', { scale: 3 }),
    num('stoneWt', { scale: 3 }),
    num('touchPercent', { scale: 3 }),
  ];

  it('orders chained targets topologically regardless of column order', () => {
    const graph = buildCalculationGraph(fields);
    expect(graph.order).toEqual(['netWt', 'fineWt']);
  });

  it('propagates a change down the chain and rounds to each target scale', () => {
    const graph = buildCalculationGraph(fields);
    const { values, changedTargets } = applyCalculations<Record<string, unknown>>(
      graph,
      { grossWt: 10.255, stoneWt: 0.25, touchPercent: 91.6 },
      ['grossWt'],
    );
    expect(values['netWt']).toBe(10.005);
    expect(values['fineWt']).toBe(9.165); // 9.16458 → 9.165
    expect(changedTargets).toEqual(['netWt', 'fineWt']);
  });

  it('only touches downstream targets and keeps the same object when nothing changed', () => {
    const graph = buildCalculationGraph(fields);
    const start = { grossWt: 10, stoneWt: 0, touchPercent: 91.6, netWt: 10, fineWt: 9.16 };
    const result = applyCalculations(graph, start, ['touchPercent']);
    expect(result.values).toBe(start); // same reference → signal won't notify
    expect(result.changedTargets).toEqual([]);
  });

  it('detects cycles', () => {
    expect(() =>
      buildCalculationGraph([num('a', { formula: 'b + 1' }), num('b', { formula: 'a + 1' })]),
    ).toThrow(CalculationGraphError);
    expect(() => buildCalculationGraph([num('a', { formula: 'a * 2' })])).toThrow(/Circular/);
  });

  it('detects unknown field references', () => {
    expect(() => buildCalculationGraph([num('a', { formula: 'missing + 1' })])).toThrow(/unknown/);
  });

  it('warns when a calculated field has no scale', () => {
    const graph = buildCalculationGraph([num('x'), num('y', { formula: 'x / 3' })]);
    expect(graph.warnings[0]).toMatch(/no scale/);
  });
});
