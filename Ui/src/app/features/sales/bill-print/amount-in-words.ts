/**
 * An amount in Indian-English words, as a tax invoice prints it: "Rupees One Lakh Twenty-Three Thousand Four Hundred
 * Fifty-Six and Seventy-Eight Paise Only".
 *
 * A pure function on the exact decimal TEXT ("123456.78", from moneyText()): it works on digit groups and never turns
 * the amount into a JS number, so no binary rounding can change a paisa. Indian grouping from the right: hundreds
 * (3 digits), then thousand, lakh and crore (2 digits each); anything above 99 crore is a number of crores
 * ("One Hundred Crore"). NUMERIC(14,2) has at most 12 integer digits, i.e. 99,999 crore.
 *
 * English only, on purpose (an exception to "all text through | msg"): number words are grammar, not captions. Hindi
 * and Gujarati have an irregular word for every number up to 99, so they need their own function, not translated texts.
 */
export function amountInWords(text: string): string {
  const match = /^(\d{1,12})(?:\.(\d{2}))?$/.exec(text);
  if (!match) throw new Error(`Not an amount with two decimals: "${text}"`);
  const rupees = match[1].replace(/^0+(?=\d)/, '');
  const paise = Number.parseInt(match[2] ?? '00', 10); // two digits: an integer 0-99, not money maths

  const parts = ['Rupees', rupees === '0' ? 'Zero' : integerWords(rupees)];
  if (paise > 0) parts.push('and', belowHundred(paise), 'Paise');
  parts.push('Only');
  return parts.join(' ');
}

const ONES = [
  '', 'One', 'Two', 'Three', 'Four', 'Five', 'Six', 'Seven', 'Eight', 'Nine', 'Ten',
  'Eleven', 'Twelve', 'Thirteen', 'Fourteen', 'Fifteen', 'Sixteen', 'Seventeen', 'Eighteen', 'Nineteen',
];
const TENS = ['', '', 'Twenty', 'Thirty', 'Forty', 'Fifty', 'Sixty', 'Seventy', 'Eighty', 'Ninety'];

/** 1-99. */
function belowHundred(n: number): string {
  if (n < 20) return ONES[n];
  const unit = n % 10;
  return unit ? `${TENS[Math.floor(n / 10)]}-${ONES[unit]}` : TENS[n / 10];
}

/** 1-999. */
function belowThousand(n: number): string {
  const hundreds = Math.floor(n / 100), rest = n % 100;
  return [hundreds ? `${ONES[hundreds]} Hundred` : '', rest ? belowHundred(rest) : ''].filter(Boolean).join(' ');
}

/** A string of digits without leading zeros, not "0". Each group is at most 3 digits, so parseInt is exact. */
function integerWords(digits: string): string {
  const take = (from: number, length: number) => {
    const start = Math.max(0, digits.length - from - length);
    const end = Math.max(0, digits.length - from);
    return end > start ? Number.parseInt(digits.slice(start, end), 10) : 0;
  };
  const crores = digits.length > 7 ? digits.slice(0, digits.length - 7) : '';
  const words = [
    crores && Number.parseInt(crores, 10) > 0 ? `${integerWords(crores.replace(/^0+(?=\d)/, ''))} Crore` : '',
    take(5, 2) ? `${belowHundred(take(5, 2))} Lakh` : '',
    take(3, 2) ? `${belowHundred(take(3, 2))} Thousand` : '',
    take(0, 3) ? belowThousand(take(0, 3)) : '',
  ];
  return words.filter(Boolean).join(' ');
}
