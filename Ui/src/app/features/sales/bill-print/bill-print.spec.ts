import { provideHttpClient } from '@angular/common/http';
import { provideHttpClientTesting } from '@angular/common/http/testing';
import { TestBed } from '@angular/core/testing';
import { afterEach, beforeEach, describe, expect, it, vi } from 'vitest';
import { MessageService } from '../../../core/services/message.service';
import { InvoiceDto } from '../bill/bill-model';
import { BillPrint } from './bill-print';
import { BillPrintService } from './bill-print.service';
import { estimateAsPrint, EstimatePrint } from '../estimate/estimate-model';
import { InvoicePrint } from './print-model';

/** A posted bill as the print call answers it: two pieces, old gold, two payments, intra-state. */
function printData(over: Partial<InvoiceDto> = {}, copyNo = 1): InvoicePrint {
  const line = (lineNo: number, item: string, huids: string | null) => ({
    lineNo, tagNo: `T${lineNo}`, itemName: item, purityName: '22K 916', huids, hsnCode: '7113',
    grossWt: 24.35, stoneWt: 1.2, netWt: 23.15, ratePerGram: 7250, metalValue: 167837.5, makingAmount: 18520, stoneAmount: 2400,
    discountAmount: 1000, taxableValue: 187757.5, cgstPercent: 1.5, sgstPercent: 1.5, igstPercent: 0,
    cgstAmount: 2816.36, sgstAmount: 2816.36, igstAmount: 0,
  });
  const bill: InvoiceDto = {
    id: 7, rowVersion: 3, status: 'POSTED', invoiceNo: 'MAIN/2627/000123', invoiceDate: '2026-12-23', partyId: 5,
    custName: 'Ramesh Patel', custPhone: '9876543210', custAddress: '4 Shanti Nagar\nAhmedabad', custStateCode: '24', custGstin: null,
    totals: {
      isInterState: false, taxRuleVersion: 'v2', taxableTotal: 375515, cgstTotal: 5632.72, sgstTotal: 5632.72, igstTotal: 0,
      invoiceTotal: 386780.44, oldGoldTotal: 42310.5, roundOff: 0.06, netPayable: 344470, paidTotal: 344470,
    },
    lines: [line(1, 'Necklace', 'AB12CD, EF34GH'), line(2, 'Ring', null)],
    oldGold: [{ lineNo: 1, description: 'Old chain', grossWt: 10, lessWt: 0.2, netWt: 9.8, touchPercent: 91.6, fineWt: 8.977, ratePerGram: 4713.25, amount: 42310.5 }],
    payments: [{ mode: 'CASH', amount: 50000, reference: null }, { mode: 'UPI', amount: 294470, reference: 'UTR4321' }],
    rateNotToday: false,
    seller: {
      name: 'Shree Ganesh Jewellers', legalName: 'Ganesh Gold Pvt Ltd', address: '12 MG Road\nAhmedabad - 380009', phone: '07926400000',
      stateCode: '24', gstin: '24AAACG1234F1Z5', bisNo: 'HM/C-1234567',
    },
    ...over,
  };
  return {
    copyNo, bill,
    taxSummary: [{ hsnCode: '7113', cgstPercent: 1.5, sgstPercent: 1.5, igstPercent: 0, taxableValue: 375515, cgstAmount: 5632.72, sgstAmount: 5632.72, igstAmount: 0 }],
    sums: { pieces: 2, grossWt: 48.7, stoneWt: 2.4, netWt: 46.3, metalValue: 335675, makingAmount: 37040, stoneAmount: 4800, discountAmount: 2000, taxableValue: 375515 },
  };
}

const TEXTS: Record<string, string> = {
  PRINT_SAMPLE_BAND: 'SAMPLE - NOT A TAX INVOICE', PRINT_ORIGINAL: 'Original for recipient', PRINT_REPRINT: 'Reprint, copy {{n}}',
  PRINT_VOID_WATERMARK: 'VOID', GST_STATE_24: '24 · Gujarat', GST_STATE_27: '27 · Maharashtra',
};

beforeEach(() => {
  TestBed.configureTestingModule({ providers: [provideHttpClient(), provideHttpClientTesting()] });
  TestBed.inject(MessageService).dictionary.set(Object.fromEntries(Object.entries(TEXTS).map(([code, text]) =>
    [code, { text, severity: 'INFO', displayType: 'INLINE' }])) as never);
});

function render(data: InvoicePrint, size: 'A4' | 'A5' = 'A4') {
  const fixture = TestBed.createComponent(BillPrint);
  fixture.componentRef.setInput('data', data);
  fixture.componentRef.setInput('size', size);
  fixture.detectChanges();
  const root = fixture.nativeElement as HTMLElement;
  const at = (selector: string) => root.querySelector<HTMLElement>(selector);
  const text = (selector: string) => at(selector)?.textContent?.replace(/\s+/g, ' ').trim();
  return { root, at, text };
}

describe('BillPrint, rest on udhaar (D24)', () => {
  const onAccount = { rest: 60000, received: 0, due: 60000, balance: 60000, balanceAfterVoid: 0, asOf: '2026-12-23' };

  it('A4: bold amounts are a little smaller, or 94,08,73,786.39 is cut off at the paper\'s edge', () => {
    const { root } = render(printData());
    expect(root.querySelector('.bp-item .num strong')?.textContent).toBe('1,87,757.50');
    // The account's line keeps its distance from the last payment.
    const css = [...document.querySelectorAll('style')].map((s) => s.textContent).join('').replace(/["']/g, '');
    expect(css).toMatch(/\.bp\[data-size=A4\] \.bp-lines \.bp-item \.num strong\s*\{\s*font-size: 0?\.92em/);
    expect(css).toMatch(/\.bp \.bp-account\s*\{\s*margin-top: 2mm/);
  });

  it('a bill paid in full prints exactly as before', () => {
    const { at } = render(printData());
    expect(at('[data-cf-part="account"]')).toBeNull();
  });

  it('prints paid and balance due as posted; a copy after a receipt adds what came in and what is due that day', () => {
    const first = render({ ...printData(), onAccount });
    expect(first.text('[data-cf-field="paidTotal"]')).toBe('3,44,470.00');
    expect(first.text('[data-cf-field="balanceDue"]')).toBe('60,000.00');
    expect(first.at('[data-cf-field="receivedSince"]')).toBeNull();
    const later = render({ ...printData({}, 2), onAccount: { ...onAccount, received: 25000, due: 35000, asOf: '2027-01-05' } });
    expect(later.text('[data-cf-field="balanceDue"]')).toBe('60,000.00');
    expect(later.text('[data-cf-field="receivedSince"]')).toBe('25,000.00');
    expect(later.text('[data-cf-field="stillDue"]')).toBe('35,000.00');
  });
});

describe('BillPrint', () => {
  it('prints the stored bill: seller, buyer, place of supply, lines, sums, totals and the amount in words', () => {
    const { text, root } = render(printData());
    expect(text('[data-cf-field="seller"]')).toContain('Shree Ganesh Jewellers');
    expect(text('[data-cf-field="seller"]')).toContain('Ganesh Gold Pvt Ltd');
    expect(text('[data-cf-field="seller"]')).toContain('24AAACG1234F1Z5');
    expect(text('[data-cf-field="seller"]')).toContain('HM/C-1234567');
    expect(text('[data-cf-field="invoiceNo"]')).toBe('MAIN/2627/000123');
    expect(text('[data-cf-field="placeOfSupply"]')).toBe('24 · Gujarat');
    expect(text('[data-cf-field="buyer"]')).toContain('Ramesh Patel');
    expect(text('[data-cf-field="buyer"]')).toContain('PRINT_UNREGISTERED'); // no GSTIN
    expect(root.querySelectorAll('.bp-item')).toHaveLength(2);
    expect(text('.bp-item')).toContain('Necklace · 22K 916');
    expect(text('.bp-item')).toContain('AB12CD, EF34GH');
    expect(text('.bp-item')).toContain('1,87,757.50');
    expect(text('.bp-item')).toContain('7,250.00'); // a rate per gram with its stored decimals, at least 2
    expect(text('.bp-sums')).toContain('3,75,515.00');
    expect(text('[data-cf-field="netPayable"]')).toBe('3,44,470.00');
    expect(text('[data-cf-field="amountInWords"]')).toBe('Rupees Three Lakh Forty-Four Thousand Four Hundred Seventy Only');
    expect(text('[data-cf-part="totals"]')).toContain('+0.06'); // round-off with its sign
    expect(text('[data-cf-part="oldGold"]')).toContain('Old chain');
    expect(text('[data-cf-part="payments"]')).toContain('(UTR4321)');
    expect(text('.bp-meta')).toContain('23/12/2026');
  });

  it('CGST + SGST bill: both columns and totals, no IGST', () => {
    const { at, text } = render(printData());
    expect(at('[data-cf-field="cgstTotal"]')!.textContent!.trim()).toBe('5,632.72');
    expect(at('[data-cf-field="sgstTotal"]')!.textContent!.trim()).toBe('5,632.72');
    expect(at('[data-cf-field="igstTotal"]')).toBeNull();
    expect(text('[data-cf-part="taxSummary"]')).toContain('PRINT_CGST_PERCENT');
    expect(text('[data-cf-part="taxSummary"]')).not.toContain('PRINT_IGST');
  });

  it('IGST bill: IGST only, and the place of supply is the buyer\'s state', () => {
    const data = printData({ custStateCode: '27', custGstin: '27AAAAA0000A1Z5' });
    data.bill.totals = { ...data.bill.totals, isInterState: true, cgstTotal: 0, sgstTotal: 0, igstTotal: 11265.45 };
    data.taxSummary = [{ ...data.taxSummary[0], cgstPercent: 0, sgstPercent: 0, igstPercent: 3, cgstAmount: 0, sgstAmount: 0, igstAmount: 11265.45 }];
    const { at, text } = render(data);
    expect(at('[data-cf-field="igstTotal"]')!.textContent!.trim()).toBe('11,265.45');
    expect(at('[data-cf-field="cgstTotal"]')).toBeNull();
    expect(text('[data-cf-part="taxSummary"]')).toContain('11,265.45');
    expect(text('[data-cf-part="taxSummary"]')).not.toContain('PRINT_CGST');
    expect(text('[data-cf-field="placeOfSupply"]')).toBe('27 · Maharashtra');
    expect(text('[data-cf-field="buyer"]')).toContain('27AAAAA0000A1Z5');
  });

  it.each(['v1-assumed', 'v1-assumed-gross', '', null])('version "%s" prints the SAMPLE band', (version) => {
    const data = printData();
    data.bill.totals = { ...data.bill.totals, taxRuleVersion: version as string };
    const { at, text } = render(data);
    expect(text('[data-cf-field="sampleBand"]')).toContain('SAMPLE - NOT A TAX INVOICE');
    // In the outer table's header, so it repeats on every page and takes its own space.
    expect(at('[data-cf-field="sampleBand"]')!.closest('thead')!.parentElement!.classList).toContain('bp-frame');
  });

  it('a confirmed version prints no band', () => {
    expect(render(printData()).at('[data-cf-field="sampleBand"]')).toBeNull();
  });

  it('copy 1 is the original for the recipient, later copies are reprints', () => {
    expect(render(printData({}, 1)).text('[data-cf-field="copyLabel"]')).toBe('Original for recipient');
    expect(render(printData({}, 3)).text('[data-cf-field="copyLabel"]')).toBe('Reprint, copy 3');
  });

  it('VOID: a band in the repeating header on every page, and outline watermarks (an SVG stroke, no fill), never a background', () => {
    const plain = render(printData());
    expect(plain.at('[data-cf-field="voidWatermark"]')).toBeNull();
    expect(plain.at('[data-cf-field="voidBand"]')).toBeNull();
    const { at, root } = render(printData({ status: 'VOID' }));
    expect(at('[data-cf-field="voidBand"]')!.closest('thead')!.parentElement!.classList).toContain('bp-frame');
    const marks = root.querySelectorAll('[data-cf-field="voidWatermark"]');
    expect(marks).toHaveLength(2); // over the bill's header and over the totals
    expect(marks[1].closest('.bp-close')).not.toBeNull();
    for (const mark of marks) {
      expect(mark.querySelector('text')!.textContent).toBe('VOID');
      expect(mark.getAttribute('style')).toBeNull();
    }
  });

  it('SAMPLE and VOID together', () => {
    const data = printData({ status: 'VOID' });
    data.bill.totals = { ...data.bill.totals, taxRuleVersion: 'v1-assumed' };
    const { at } = render(data);
    expect(at('[data-cf-field="sampleBand"]')).not.toBeNull();
    expect(at('[data-cf-field="voidBand"]')).not.toBeNull();
    expect(at('[data-cf-field="voidWatermark"]')).not.toBeNull();
  });

  it('prints no PAN anywhere, even when the answer carried one', () => {
    const data = printData();
    // Not part of the answer today; if a later change ever sends it, the page still must not show it.
    Object.assign(data.bill, { pan: 'QWERT9876Y', panLast4: '876Y' });
    const { root } = render(data);
    expect(root.textContent).not.toMatch(/QWERT9876Y|876Y|\bPAN\b/i);
  });

  it('a walk-in with no name prints the walk-in text, never an empty "Bill to" line', () => {
    expect(render(printData({ partyId: null, custName: null })).text('.bp-buyer__name')).toBe('BILL_WALK_IN');
    expect(render(printData({ partyId: null, custName: '  ' })).text('.bp-buyer__name')).toBe('BILL_WALK_IN');
    expect(render(printData()).text('.bp-buyer__name')).toBe('Ramesh Patel');
  });

  it('shows the paper size as a named page', () => {
    expect(render(printData(), 'A5').at('.bp')!.dataset['size']).toBe('A5');
  });
});

describe('an estimate on the same page (D19)', () => {
  const estimate = (): InvoicePrint => {
    const { bill, taxSummary, sums } = printData({ custGstin: '27AAAAA0000A1Z5' });
    // Built from a paid bill on purpose: whatever is there, none of it may reach the estimate's page.
    return estimateAsPrint({
      taxSummary, sums,
      estimate: { ...bill, estimateNo: 'MAIN/E2627/000007', estimateDate: '2026-12-23', validUntil: '2026-12-25' },
    } as unknown as EstimatePrint);
  };

  it('repeats its band with the last day; no tax invoice, number, copy, payment, GSTIN, BIS licence or signature', () => {
    const { root, text, at } = render(estimate());
    expect(text('thead [data-cf-field="estimateBand"]')).toBe('PRINT_ESTIMATE_BAND');
    expect(at('.bp-frame > thead [data-cf-field="validUntil"]')).not.toBeNull();
    expect(text('[data-cf-field="estimateNo"]')).toBe('MAIN/E2627/000007');
    expect(text('[data-cf-field="netPayable"]')).toBe('3,44,470.00');
    expect(at('[data-cf-field="estimateNote"]')).not.toBeNull();
    expect(text('[data-cf-part="oldGold"] caption')).toBe('PRINT_ESTIMATE_OLD_GOLD'); // not "received": the customer keeps it
    for (const gone of ['[data-cf-part="payments"]', '[data-cf-field="invoiceNo"]', '[data-cf-field="copyLabel"]', '[data-cf-field="sampleBand"]',
      '[data-cf-field="placeOfSupply"]', '.bp-sign']) expect(at(gone)).toBeNull();
    const all = root.textContent!;
    for (const word of ['PRINT_TAX_INVOICE', 'PRINT_GSTIN', 'PRINT_PAID', 'PRINT_BIS', 'PRINT_INVOICE', 'PRINT_NET_PAYABLE', 'UTR4321',
      '24AAACG1234F1Z5', '27AAAAA0000A1Z5', 'HM/C-1234567', 'PAN']) expect(all).not.toContain(word);
  });

  it('shows no payment even when the data has one', () => {
    const data = estimate();
    data.bill.payments = [{ mode: 'CASH', amount: 500, reference: null }];
    expect(render(data).at('[data-cf-part="payments"]')).toBeNull();
  });
});

describe('BillPrintService', () => {
  afterEach(() => vi.restoreAllMocks());

  it('renders the page into a host under <body>, prints, and removes it on afterprint', async () => {
    const service = TestBed.inject(BillPrintService);
    let seen: { host: Element | null; printing: boolean; doc: string; page: string } | null = null;
    vi.spyOn(window, 'print').mockImplementation(() => {
      seen = {
        host: document.body.querySelector(':scope > .cf-print-host [data-cf-part="billPrint"]'),
        printing: document.body.classList.contains('cf-printing'),
        doc: document.documentElement.style.getPropertyValue('--cf-print-doc'),
        page: document.documentElement.style.getPropertyValue('--cf-print-page'),
      };
      window.dispatchEvent(new Event('afterprint'));
    });

    await service.print(printData(), 'A5');

    expect(seen!.host).not.toBeNull();
    expect(seen!.printing).toBe(true);
    expect(seen!.doc).toBe('"MAIN/2627/000123"');
    expect(seen!.page).toBe('"PRINT_PAGE"');
    expect(document.querySelector('.cf-print-host')).toBeNull();
    expect(document.body.classList).not.toContain('cf-printing');
    expect(document.documentElement.style.getPropertyValue('--cf-print-doc')).toBe('');
  });

  it('load() fetches the print page once; a failed load is tried again the next time', async () => {
    const service = TestBed.inject(BillPrintService);
    const page = vi.fn<() => Promise<unknown>>()
      .mockRejectedValueOnce(new TypeError('Failed to fetch dynamically imported module'))
      .mockResolvedValue({ BillPrint });
    (service as unknown as { importPage: typeof page }).importPage = page;
    await expect(service.load()).rejects.toThrow(TypeError);
    await service.load();
    await service.load();
    expect(page).toHaveBeenCalledTimes(2);
  });

  it('remembers the paper per browser', () => {
    const service = TestBed.inject(BillPrintService);
    service.setSize('A5');
    expect(service.size()).toBe('A5');
    service.setSize('A4');
    expect(service.size()).toBe('A4');
  });
});
