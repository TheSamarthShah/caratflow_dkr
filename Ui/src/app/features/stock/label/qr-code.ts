/**
 * A small QR encoder, only as big as a label needs: version 1 (21 x 21 modules), capitals and digits, up to 20 characters,
 * which is exactly what `inventory.tag.tag_no` can hold. After ISO/IEC 18004. No library, so here is how it works.
 *
 * A QR code is a list of bytes, "codewords", painted into a square:
 *
 *   text ──1──> bits ──2──> data codewords ──3──> + error correction ──4──> painted ──5──> masked, labelled
 *
 *   1. Characters become numbers, two at a time (dataCodewords).
 *   2. The bits are cut into bytes and filled up to the fixed number of the version and level.
 *   3. Extra bytes are calculated from them, so a scanner can repair dirt and scratches (errorCorrection).
 *   4. The three big squares, the dotted "timing" lines and then all bits go to their fixed places (paint).
 *   5. A pattern flips about half of the modules, so that no large empty or chequered area confuses the scanner. Fifteen
 *      bits next to the squares say which pattern and which level was used (formatBits).
 *
 * Every step is exported, because every step is tested against published values, not only the whole against itself.
 */

/** Side of a version 1 code in modules (the small squares). */
export const QR_SIZE = 21;
/** The white border ("quiet zone") a scanner needs on each side, in modules. */
export const QR_QUIET = 4;
/** The longest text of version 1 at level M. */
export const QR_MAX_LENGTH = 20;

/** How much of the code may be unreadable: M about 15 %, Q 25 %, H 30 %. (L, 7 %, is never needed here.) */
export type QrLevel = 'M' | 'Q' | 'H';

/** Version 1 always has 26 codewords; the level decides how many are data and how many repair it. */
const LEVELS: Record<QrLevel, { data: number; repair: number; maxLength: number; bits: number }> = {
  M: { data: 16, repair: 10, maxLength: 20, bits: 0b00 },
  Q: { data: 13, repair: 13, maxLength: 16, bits: 0b11 },
  H: { data: 9, repair: 17, maxLength: 10, bits: 0b10 },
};

/** The 45 characters of alphanumeric mode. Its index is a character's value: '0' = 0, 'A' = 10, ':' = 44. */
const ALPHANUMERIC = '0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZ $%*+-./:';

/** The strongest level the text fits in: all three have the same size on paper, so more repair costs nothing. */
export function qrLevelFor(text: string): QrLevel {
  const level = (['H', 'Q', 'M'] as const).find((l) => text.length <= LEVELS[l].maxLength);
  if (!level) throw new Error(`QR: "${text}" is longer than ${QR_MAX_LENGTH} characters`);
  return level;
}

/** Steps 1 and 2: the text as exactly as many bytes as the level holds. */
export function dataCodewords(text: string, level: QrLevel): number[] {
  if (!text.length || text.length > LEVELS[level].maxLength) throw new Error(`QR: ${text.length} characters do not fit level ${level}`);
  const values = [...text].map((c) => {
    const value = ALPHANUMERIC.indexOf(c);
    if (value < 0) throw new Error(`QR: "${c}" is not a capital letter or digit`);
    return value;
  });
  // The mode (0010 = alphanumeric) and the length in 9 bits.
  let bits = '0010' + binary(values.length, 9);
  // Two characters make one number below 45 * 45 = 2025, which fits in 11 bits: 5.5 bits a character instead of 8.
  for (let i = 0; i < values.length; i += 2) {
    bits += i + 1 < values.length ? binary(values[i] * 45 + values[i + 1], 11) : binary(values[i], 6);
  }
  const room = LEVELS[level].data * 8;
  bits += '0'.repeat(Math.min(4, room - bits.length)); // "the text ends here"
  bits += '0'.repeat((8 - (bits.length % 8)) % 8); // up to a whole byte
  const bytes = (bits.match(/.{8}/g) ?? []).map((b) => parseInt(b, 2));
  // The rest is filled with 236, 17, 236, 17 ... as the standard says.
  for (let pad = 236; bytes.length < LEVELS[level].data; pad = pad === 236 ? 17 : 236) bytes.push(pad);
  return bytes;
}

const binary = (value: number, length: number) => value.toString(2).padStart(length, '0');

/**
 * Multiplying in GF(256), a number system with only 256 numbers, one per byte. Adding two of them is XOR, so nothing ever
 * overflows; multiplying is shift-and-add as on paper, and whenever the result leaves 8 bits it is folded back with
 * x^8 + x^4 + x^3 + x^2 + 1 (0x11d), the polynomial QR codes use. Every number except 0 can be divided by.
 */
function multiply(a: number, b: number): number {
  let product = 0;
  for (; b > 0; b >>= 1) {
    if (b & 1) product ^= a;
    a = a & 0x80 ? (a << 1) ^ 0x11d : a << 1;
  }
  return product;
}

/**
 * Step 3, Reed-Solomon. Read the data bytes as the coefficients of a polynomial and divide it by the "generator"
 * (x - 1)(x - 2)(x - 4)(x - 8)..., one factor per repair byte. The remainder is appended. Data and remainder together are
 * then divisible by the generator; a damaged code is not, and the way it fails tells the scanner which bytes are wrong
 * and what they were: `repair` bytes repair repair / 2 wrong ones.
 */
export function errorCorrection(data: readonly number[], repair: number): number[] {
  // The generator, highest power first, without its leading 1.
  let generator = [1];
  for (let i = 0, root = 1; i < repair; i++, root = multiply(root, 2)) {
    // times (x - root); minus is the same as plus here
    generator = [...generator, 0].map((c, k) => c ^ (k > 0 ? multiply(generator[k - 1], root) : 0));
  }
  const divisor = generator.slice(1);
  // Long division: each data byte in turn cancels the leading coefficient.
  let remainder: number[] = new Array<number>(repair).fill(0);
  for (const byte of data) {
    const factor = byte ^ remainder[0];
    remainder = [...remainder.slice(1), 0].map((r, i) => r ^ multiply(divisor[i], factor));
  }
  return remainder;
}

/**
 * The fifteen bits that name level and mask: five bits, then ten that protect them (a BCH code: the remainder of another
 * division, with bits instead of bytes). The final XOR keeps them from being all white.
 */
export function formatBits(level: QrLevel, mask: number): number {
  const five = (LEVELS[level].bits << 3) | mask;
  let rest = five << 10;
  for (let bit = 14; bit >= 10; bit--) if ((rest >> bit) & 1) rest ^= 0b10100110111 << (bit - 10);
  return ((five << 10) | rest) ^ 0b101010000010010;
}

/** The eight masks: true = flip this module. */
const MASKS: readonly ((row: number, col: number) => boolean)[] = [
  (r, c) => (r + c) % 2 === 0,
  (r) => r % 2 === 0,
  (_, c) => c % 3 === 0,
  (r, c) => (r + c) % 3 === 0,
  (r, c) => (Math.floor(r / 2) + Math.floor(c / 3)) % 2 === 0,
  (r, c) => ((r * c) % 2) + ((r * c) % 3) === 0,
  (r, c) => (((r * c) % 2) + ((r * c) % 3)) % 2 === 0,
  (r, c) => (((r + c) % 2) + ((r * c) % 3)) % 2 === 0,
];

/** modules[row][col], true = black. */
export type QrModules = readonly (readonly boolean[])[];

/** Steps 4 and 5 for one mask. `codewords`: all 26, data first. */
export function paint(codewords: readonly number[], level: QrLevel, mask: number): QrModules {
  // null = still free: whatever is free after the fixed patterns takes the data.
  const m: (boolean | null)[][] = Array.from({ length: QR_SIZE }, () => new Array<boolean | null>(QR_SIZE).fill(null));
  const last = QR_SIZE - 1;

  // The three big squares, each with a white line around it. A scanner finds the code by them, at any angle.
  for (const [top, left] of [[0, 0], [0, last - 6], [last - 6, 0]]) {
    for (let r = -1; r <= 7; r++) {
      for (let c = -1; c <= 7; c++) {
        if (m[top + r]?.[left + c] === undefined) continue; // outside the code
        const ring = Math.max(Math.abs(r - 3), Math.abs(c - 3)); // 0 = the centre, 3 = the outer ring, 4 = the white line
        m[top + r][left + c] = ring !== 2 && ring !== 4;
      }
    }
  }
  // The timing lines, black and white in turn: the scanner's ruler for the size of a module.
  for (let i = 8; i < QR_SIZE - 8; i++) m[6][i] = m[i][6] = i % 2 === 0;

  // The format bits, twice, so that dirt on one copy does no harm; and one module that is always black.
  const format = formatBits(level, mask);
  for (let i = 0; i < 15; i++) {
    const black = ((format >> i) & 1) === 1;
    // Around the top left square: up column 8, then left along row 8, stepping over the timing lines.
    if (i < 8) m[i < 6 ? i : i + 1][8] = black;
    else m[8][i === 8 ? 7 : 14 - i] = black;
    // Split between the other two squares.
    if (i < 8) m[8][last - i] = black;
    else m[QR_SIZE - 15 + i][8] = black;
  }
  m[QR_SIZE - 8][8] = true;

  // The data: a snake two modules wide, up and down, from the bottom right corner to the left.
  const bits = codewords.map((byte) => binary(byte, 8)).join('');
  let next = 0;
  let up = true;
  for (let right = last; right > 0; right -= 2) {
    if (right === 6) right--; // the vertical timing line has no room for a pair
    for (let step = 0; step < QR_SIZE; step++) {
      const row = up ? last - step : step;
      for (const col of [right, right - 1]) {
        if (m[row][col] === null) m[row][col] = (bits[next++] === '1') !== MASKS[mask](row, col);
      }
    }
    up = !up;
  }
  return m as boolean[][];
}

/** How hard a code is to read, by the standard's four rules. The mask with the lowest number wins. */
export function penalty(m: QrModules): number {
  const lines = [...m, ...m[0].map((_, c) => m.map((row) => row[c]))].map((line) => line.map((black) => (black ? '1' : '0')).join(''));
  let points = 0;
  for (const line of lines) {
    // 1. Five or more of one colour in a row.
    for (const run of line.match(/0{5,}|1{5,}/g) ?? []) points += run.length - 2;
    // 3. What looks like the middle of a big square. The lookahead (?=...) also finds matches that overlap.
    points += 40 * [...line.matchAll(/(?=10111010000|00001011101)/g)].length;
  }
  // 2. Blocks of 2 x 2 in one colour.
  for (let r = 0; r < QR_SIZE - 1; r++) {
    for (let c = 0; c < QR_SIZE - 1; c++) {
      if (m[r][c] === m[r][c + 1] && m[r][c] === m[r + 1][c] && m[r][c] === m[r + 1][c + 1]) points += 3;
    }
  }
  // 4. Far from half black: ten points for each full 5 % away from 50 %.
  const black = m.flat().filter(Boolean).length;
  points += 10 * Math.floor(Math.abs((black * 100) / (QR_SIZE * QR_SIZE) - 50) / 5);
  return points;
}

/** The whole way: a tag number to its modules. Lower case is made upper case, as tag numbers are stored. */
export function qrCode(text: string): QrModules {
  const value = text.toUpperCase();
  const level = qrLevelFor(value);
  const data = dataCodewords(value, level);
  const all = [...data, ...errorCorrection(data, LEVELS[level].repair)];
  const codes = MASKS.map((_, mask) => paint(all, level, mask));
  const points = codes.map(penalty);
  return codes[points.indexOf(Math.min(...points))];
}

/**
 * The black modules as one SVG path. Neighbours in a row become one bar, and everything is one shape: separate squares
 * would show hairlines between them where the printer's dots and the squares' edges round differently.
 * @param dots how many printer dots one module is wide: a WHOLE number, or some modules would come out a dot wider.
 */
export function qrPath(modules: QrModules, x: number, y: number, dots: number): string {
  let path = '';
  modules.forEach((row, r) => {
    for (let c = 0; c < row.length; c++) {
      if (!row[c]) continue;
      let end = c;
      while (row[end]) end++;
      path += `M${x + c * dots} ${y + r * dots}h${(end - c) * dots}v${dots}h${(c - end) * dots}z`;
      c = end;
    }
  });
  return path;
}
