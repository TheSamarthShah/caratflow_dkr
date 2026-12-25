import jsQR from 'jsqr';
import { describe, expect, it } from 'vitest';
import { dataCodewords, errorCorrection, formatBits, paint, QR_QUIET, QR_SIZE, qrCode, qrLevelFor, QrModules, qrPath } from './qr-code';

const bits = (bytes: readonly number[]) => bytes.map((b) => b.toString(2).padStart(8, '0')).join('');
/** Rows as hexadecimal numbers, the leftmost module first. */
const rows = (m: QrModules) => m.map((row) => parseInt(row.map((b) => (b ? 1 : 0)).join(''), 2).toString(16).padStart(6, '0')).join(' ');

/** Draws the SVG path into pixels, one pixel per printer dot, by filling its bars: nothing of the encoder is reused. */
function pixels(path: string, size: number) {
  const image = new Uint8ClampedArray(size * size * 4).fill(255);
  for (const [, x, y, w, h] of path.matchAll(/M(\d+) (\d+)h(\d+)v(\d+)h-\d+z/g)) {
    for (let r = +y; r < +y + +h; r++) for (let c = +x; c < +x + +w; c++) image.set([0, 0, 0, 255], (r * size + c) * 4);
  }
  return image;
}

/** What jsQR, another program, reads from the drawn code. */
function read(text: string, dots: number): string | undefined {
  const size = (QR_SIZE + 2 * QR_QUIET) * dots;
  return jsQR(pixels(qrPath(qrCode(text), QR_QUIET * dots, QR_QUIET * dots, dots), size), size, size)?.data;
}

describe('QR code against published values', () => {
  it('makes the bits of the example AC-42 at level H (ISO/IEC 18004, alphanumeric mode)', () => {
    // mode, length, "AC" = 462, "-4" = 1849, "2" = 2, end
    expect(bits(dataCodewords('AC-42', 'H')).startsWith('0010' + '000000101' + '00111001110' + '11100111001' + '000010' + '0000')).toBe(true);
    expect(dataCodewords('AC-42', 'H')).toHaveLength(9);
  });

  it('repairs with the bytes of the example 01234567 at level M (ISO/IEC 18004, annex I)', () => {
    const data = [0x10, 0x20, 0x0c, 0x56, 0x61, 0x80, 0xec, 0x11, 0xec, 0x11, 0xec, 0x11, 0xec, 0x11, 0xec, 0x11];
    expect(errorCorrection(data, 10)).toEqual([0xa5, 0x24, 0xd4, 0xc1, 0xed, 0x36, 0xc7, 0x87, 0x2c, 0x55]);
  });

  it('has the format bits of the standard\'s table (annex C)', () => {
    expect(formatBits('M', 0)).toBe(0b101010000010010);
    expect(formatBits('M', 5)).toBe(0b100000011001110); // the worked example
    expect(formatBits('Q', 0)).toBe(0b011010101011111);
    expect(formatBits('H', 0)).toBe(0b001011010001001);
    expect(formatBits('H', 7)).toBe(0b000100000111011);
  });

  // Made once with another encoder (npm "qrcode" 1.5, not a dependency), for each level, module by module.
  it.each([
    ['RG00042', '1fdf7f 104241 17425d 175d5d 17455d 104341 1fd57f 000d00 05d389 0a2089 017ad6 063d4a 19ea16 00146a 1fc726 105039 1758a5 17452a 1759dd 10417b 1fcb15'],
    ['ABC00042', '1fd07f 104341 17465d 17565d 17475d 104c41 1fd57f 000400 05d589 171720 1bde26 14133a 14406a 001cec 1fc2d5 10582a 175357 174a5a 175c85 10484b 1fc775'],
    ['ABCDEF00042', '1fc27f 105441 174b5d 175c5d 175d5d 104441 1fd57f 001a00 0bdeda 1e331f 1b6d6e 000e14 17f3d4 001105 1fcbf3 105693 17566b 175b1c 174477 1050ce 1fce36'],
    ['ABCDEF00000000000042', '1fda7f 105e41 17545d 17445d 17575d 104b41 1fd57f 000900 13f297 00bc5f 1de56e 059514 02d3f4 0011c5 1fd9b2 105950 175768 175b1c 1747f7 1041ce 1fd9b6'],
  ])('is the same code as another encoder makes: %s', (text, expected) => {
    expect(rows(qrCode(text))).toBe(expected);
  });
});

describe('QR code read by another program (jsQR)', () => {
  it.each(['RG00042', 'ABC00042', 'ABCDEF00042', 'ABCDEF00000000000042', 'A1', 'TEST', 'OLD-1/12.345', 'A-7/B.9-00000000042'])('%s, 2 and 3 dots per module', (text) => {
    expect(read(text, 2)).toBe(text);
    expect(read(text, 3)).toBe(text);
  });

  it('every mask, not only the ones the tag numbers happen to choose', () => {
    const data = dataCodewords('RG00042', 'H');
    for (let mask = 0; mask < 8; mask++) {
      const size = (QR_SIZE + 2 * QR_QUIET) * 3;
      const code = paint([...data, ...errorCorrection(data, 17)], 'H', mask);
      expect(jsQR(pixels(qrPath(code, 12, 12, 3), size), size, size)?.data, `mask ${mask}`).toBe('RG00042');
    }
  });

  it('is still read with a scratch across it', () => {
    const size = (QR_SIZE + 2 * QR_QUIET) * 3;
    const image = pixels(qrPath(qrCode('RG00042'), 12, 12, 3), size);
    for (let r = 45; r < 51; r++) for (let c = 36; c < 75; c++) image.set([255, 255, 255, 255], (r * size + c) * 4);
    expect(jsQR(image, size, size)?.data).toBe('RG00042');
  });
});

describe('what the encoder refuses', () => {
  it('uses the strongest level that fits: 10, 16 and 20 characters', () => {
    expect([10, 11, 16, 17, 20].map((n) => qrLevelFor('A'.repeat(n)))).toEqual(['H', 'Q', 'Q', 'M', 'M']);
  });

  it('a text that is too long or has other characters', () => {
    expect(() => qrCode('A'.repeat(21))).toThrow(/longer than 20/);
    expect(() => qrCode('RG_1')).toThrow(/not a capital letter or digit/);
    expect(() => qrCode('')).toThrow();
  });

  it('treats lower case as the capitals tag numbers are stored in', () => {
    expect(rows(qrCode('rg00042'))).toBe(rows(qrCode('RG00042')));
  });
});
