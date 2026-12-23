import { describe, expect, it } from 'vitest';
import { amountInWords } from './amount-in-words';
import { isSample, moneyText } from './print-model';

describe('amountInWords', () => {
  it.each([
    ['0.00', 'Rupees Zero Only'],
    ['1.00', 'Rupees One Only'],
    ['99.00', 'Rupees Ninety-Nine Only'],
    ['100.00', 'Rupees One Hundred Only'],
    ['100000.00', 'Rupees One Lakh Only'],
    ['10000000.00', 'Rupees One Crore Only'],
    ['1234.56', 'Rupees One Thousand Two Hundred Thirty-Four and Fifty-Six Paise Only'],
    ['0.05', 'Rupees Zero and Five Paise Only'],
    ['168840.00', 'Rupees One Lakh Sixty-Eight Thousand Eight Hundred Forty Only'],
    ['9999999.99', 'Rupees Ninety-Nine Lakh Ninety-Nine Thousand Nine Hundred Ninety-Nine and Ninety-Nine Paise Only'],
    ['1000000000.00', 'Rupees One Hundred Crore Only'],
    ['999999999999.00',
      'Rupees Ninety-Nine Thousand Nine Hundred Ninety-Nine Crore Ninety-Nine Lakh Ninety-Nine Thousand Nine Hundred Ninety-Nine Only'],
    ['10101010.00', 'Rupees One Crore One Lakh One Thousand Ten Only'],
    ['20', 'Rupees Twenty Only'],
  ])('%s', (text, words) => {
    expect(amountInWords(text)).toBe(words);
  });

  it.each(['1234.5', '1,234.00', '-1.00', '1e3', '', '1234.567', '1000000000000.00'])('refuses "%s"', (text) => {
    expect(() => amountInWords(text)).toThrow();
  });
});

describe('moneyText: a JSON number to its exact two-decimal text', () => {
  // 1234.50 arrives as the number 1234.5: fifty paise, not five.
  it.each([
    [1234.5, '1234.50', 'Rupees One Thousand Two Hundred Thirty-Four and Fifty Paise Only'],
    [1234.05, '1234.05', 'Rupees One Thousand Two Hundred Thirty-Four and Five Paise Only'],
    [1234.50, '1234.50', 'Rupees One Thousand Two Hundred Thirty-Four and Fifty Paise Only'],
    [0, '0.00', 'Rupees Zero Only'],
    [9999999.99, '9999999.99', 'Rupees Ninety-Nine Lakh Ninety-Nine Thousand Nine Hundred Ninety-Nine and Ninety-Nine Paise Only'],
  ])('%s', (value, text, words) => {
    expect(moneyText(value)).toBe(text);
    expect(amountInWords(moneyText(value))).toBe(words);
  });

  it.each([1.005, -1, Number.NaN])('refuses %s instead of rounding it', (value) => {
    expect(() => moneyText(value)).toThrow();
  });
});

describe('isSample', () => {
  it.each([
    ['v1-assumed', true], ['v1-assumed-gross', true], ['V2-ASSUMED', true], ['', true], ['  ', true], [null, true], [undefined, true],
    ['v2', false],
  ])('%s → %s', (version, sample) => {
    expect(isSample(version)).toBe(sample);
  });
});
