import { Decimal } from './decimal';

/**
 * A tiny, safe formula compiler for the `formula` property of a FieldDef.
 *
 * Formulas come from the database, so they must NEVER reach eval() / new Function().
 * Instead the text is tokenized and parsed into an AST (abstract syntax tree) by a
 * recursive-descent parser. Each grammar rule below is one function, and operator
 * precedence comes from which function calls which:
 *
 *   expr    := term  (('+' | '-') term)*
 *   term    := unary (('*' | '/') unary)*
 *   unary   := '-' unary | primary
 *   primary := NUMBER | IDENT | IDENT '(' expr (',' expr)* ')' | '(' expr ')'
 *
 * Supported functions: min(a, b, ...), max(a, b, ...), abs(a), round(a, n).
 * Evaluation uses Decimal, so results are exact.
 */

export type FormulaNode =
  | { kind: 'num'; value: Decimal }
  | { kind: 'ref'; field: string }
  | { kind: 'neg'; arg: FormulaNode }
  | { kind: 'bin'; op: '+' | '-' | '*' | '/'; left: FormulaNode; right: FormulaNode }
  | { kind: 'call'; fn: FormulaFunction; args: FormulaNode[] };

export type FormulaFunction = 'min' | 'max' | 'abs' | 'round';

export interface CompiledFormula {
  readonly source: string;
  readonly ast: FormulaNode;
  /** Field names referenced by the formula (deduplicated). Used to build the dependency graph. */
  readonly refs: readonly string[];
}

export class FormulaError extends Error {
  constructor(
    message: string,
    readonly formula: string,
    readonly position: number,
  ) {
    super(`${message} at position ${position} in "${formula}"`);
    this.name = 'FormulaError';
  }
}

type Token =
  | { type: 'num'; text: string; pos: number }
  | { type: 'ident'; text: string; pos: number }
  | { type: 'op'; text: '+' | '-' | '*' | '/' | '(' | ')' | ','; pos: number }
  | { type: 'end'; pos: number };

const FUNCTION_ARITY: Record<FormulaFunction, [min: number, max: number]> = {
  min: [1, Infinity],
  max: [1, Infinity],
  abs: [1, 1],
  round: [2, 2],
};

function tokenize(source: string): Token[] {
  const tokens: Token[] = [];
  let i = 0;
  while (i < source.length) {
    const ch = source[i];
    if (/\s/.test(ch)) {
      i++;
    } else if (/[0-9.]/.test(ch)) {
      const match = /^(\d+\.?\d*|\.\d+)/.exec(source.slice(i));
      if (!match) throw new FormulaError('Invalid number', source, i);
      tokens.push({ type: 'num', text: match[0], pos: i });
      i += match[0].length;
    } else if (/[A-Za-z_]/.test(ch)) {
      const match = /^[A-Za-z_][A-Za-z0-9_]*/.exec(source.slice(i))!;
      tokens.push({ type: 'ident', text: match[0], pos: i });
      i += match[0].length;
    } else if ('+-*/(),'.includes(ch)) {
      tokens.push({ type: 'op', text: ch as '+', pos: i });
      i++;
    } else {
      throw new FormulaError(`Unexpected character '${ch}'`, source, i);
    }
  }
  tokens.push({ type: 'end', pos: source.length });
  return tokens;
}

export function compileFormula(source: string): CompiledFormula {
  const tokens = tokenize(source);
  let index = 0;
  const refs = new Set<string>();

  const peek = (): Token => tokens[index];
  const next = (): Token => tokens[index++];
  const isOp = (text: string): boolean => {
    const t = peek();
    return t.type === 'op' && t.text === text;
  };
  const expectOp = (text: string): void => {
    if (!isOp(text)) throw new FormulaError(`Expected '${text}'`, source, peek().pos);
    index++;
  };

  function parseExpr(): FormulaNode {
    let node = parseTerm();
    while (isOp('+') || isOp('-')) {
      const op = (next() as { text: '+' | '-' }).text;
      node = { kind: 'bin', op, left: node, right: parseTerm() };
    }
    return node;
  }

  function parseTerm(): FormulaNode {
    let node = parseUnary();
    while (isOp('*') || isOp('/')) {
      const op = (next() as { text: '*' | '/' }).text;
      node = { kind: 'bin', op, left: node, right: parseUnary() };
    }
    return node;
  }

  function parseUnary(): FormulaNode {
    if (isOp('-')) {
      next();
      return { kind: 'neg', arg: parseUnary() };
    }
    if (isOp('+')) {
      next();
      return parseUnary();
    }
    return parsePrimary();
  }

  function parsePrimary(): FormulaNode {
    const token = next();
    if (token.type === 'num') {
      const value = Decimal.parse(token.text);
      if (!value) throw new FormulaError('Invalid number', source, token.pos);
      return { kind: 'num', value };
    }
    if (token.type === 'ident') {
      if (isOp('(')) return parseCall(token.text, token.pos);
      refs.add(token.text);
      return { kind: 'ref', field: token.text };
    }
    if (token.type === 'op' && token.text === '(') {
      const inner = parseExpr();
      expectOp(')');
      return inner;
    }
    throw new FormulaError('Unexpected token', source, token.pos);
  }

  function parseCall(name: string, pos: number): FormulaNode {
    const fn = name.toLowerCase() as FormulaFunction;
    if (!(fn in FUNCTION_ARITY)) throw new FormulaError(`Unknown function '${name}'`, source, pos);
    expectOp('(');
    const args: FormulaNode[] = [parseExpr()];
    while (isOp(',')) {
      next();
      args.push(parseExpr());
    }
    expectOp(')');

    const [min, max] = FUNCTION_ARITY[fn];
    if (args.length < min || args.length > max) {
      throw new FormulaError(`Wrong number of arguments for ${fn}()`, source, pos);
    }
    if (fn === 'round' && args[1].kind !== 'num') {
      throw new FormulaError('round() scale must be a number literal', source, pos);
    }
    return { kind: 'call', fn, args };
  }

  const ast = parseExpr();
  if (peek().type !== 'end') throw new FormulaError('Unexpected trailing input', source, peek().pos);
  return { source, ast, refs: [...refs] };
}

/**
 * Evaluates a compiled formula.
 *
 * Empty-value policy (chosen for counter UX):
 *  - If EVERY referenced field is empty → null (a blank new line stays blank instead of showing 0.000).
 *  - Otherwise, empty refs count as 0 (stoneWt left blank means no stones, so netWt = grossWt).
 *  - A ref holding a non-numeric value, or a division by zero → null.
 */
export function evaluateFormula(
  formula: CompiledFormula,
  values: Readonly<Record<string, unknown>>,
): Decimal | null {
  let anyPresent = formula.refs.length === 0;
  const resolved = new Map<string, Decimal | null>();

  for (const field of formula.refs) {
    const raw = values[field];
    if (raw === null || raw === undefined || raw === '') {
      resolved.set(field, Decimal.ZERO);
      continue;
    }
    const decimal = Decimal.from(raw);
    if (!decimal) return null; // invalid input somewhere upstream → don't guess
    resolved.set(field, decimal);
    anyPresent = true;
  }
  if (!anyPresent) return null;

  const evaluate = (node: FormulaNode): Decimal | null => {
    switch (node.kind) {
      case 'num':
        return node.value;
      case 'ref':
        return resolved.get(node.field) ?? null;
      case 'neg':
        return evaluate(node.arg)?.neg() ?? null;
      case 'bin': {
        const left = evaluate(node.left);
        const right = evaluate(node.right);
        if (!left || !right) return null;
        switch (node.op) {
          case '+': return left.plus(right);
          case '-': return left.minus(right);
          case '*': return left.times(right);
          case '/': return left.div(right);
        }
        return null;
      }
      case 'call': {
        const args = node.args.map(evaluate);
        if (args.some((a) => a === null)) return null;
        const nums = args as Decimal[];
        switch (node.fn) {
          case 'abs': return nums[0].abs();
          case 'round': return nums[0].round(nums[1].toNumber());
          case 'min': return nums.reduce((a, b) => (b.compare(a) < 0 ? b : a));
          case 'max': return nums.reduce((a, b) => (b.compare(a) > 0 ? b : a));
        }
      }
    }
  };

  return evaluate(formula.ast);
}
