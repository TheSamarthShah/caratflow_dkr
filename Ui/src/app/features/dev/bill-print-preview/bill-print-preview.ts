import { Component, DestroyRef, inject, OnInit, ViewEncapsulation } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { Decimal } from '@cf/ui/core';
import { InvoiceDto, Row } from '../../sales/bill/bill-model';
import { estimateAsPrint } from '../../sales/estimate/estimate-model';
import { BillPrintService } from '../../sales/bill-print/bill-print.service';
import { InvoicePrint, PaperSize } from '../../sales/bill-print/print-model';

/**
 * Dev only (/dev/bill-print, isDevMode): mounts the printed tax invoice with a MADE-UP bill, through the same
 * BillPrintService.mount() a real print uses, so headless Chrome can print it to PDF and every page can be looked at.
 * Query: size=A4|A5, items=N, igst=1, gold=1, sample=1, void=1, copy=N, max=1 (every money total 99,99,99,999.99 and the
 * weight sums 9,999.999: the widest figures the totals must fit), walkin=1 (no customer name), estimate=1. Nothing here talks to the API.
 * Sets body[data-print-ready] once the page is in place.
 */
@Component({
  selector: 'app-bill-print-preview',
  template: '',
  styleUrl: './bill-print-preview.scss',
  encapsulation: ViewEncapsulation.None,
})
export class BillPrintPreview implements OnInit {
  private readonly route = inject(ActivatedRoute);
  private readonly printer = inject(BillPrintService);
  private readonly destroyRef = inject(DestroyRef);

  async ngOnInit() {
    const q = this.route.snapshot.queryParamMap;
    const size: PaperSize = q.get('size')?.toUpperCase() === 'A5' ? 'A5' : 'A4';
    let data = fakeBill({
      items: Number(q.get('items') ?? 12), igst: q.get('igst') === '1', gold: q.get('gold') === '1',
      sample: q.get('sample') === '1', void: q.get('void') === '1', copy: Number(q.get('copy') ?? 1),
    });
    if (q.get('max') === '1') widest(data);
    if (q.get('walkin') === '1') Object.assign(data.bill, { partyId: null, custName: null, custPhone: null, custAddress: null });
    // An estimate (D19) through the same mapping a real one takes, from data that still HAS payments and a GSTIN.
    if (q.get('estimate') === '1') data = asEstimate(data);
    document.body.classList.add('cf-print-preview');
    const unmount = await this.printer.mount(data, size);
    document.body.dataset['printReady'] = 'true';
    this.destroyRef.onDestroy(() => {
      unmount();
      document.body.classList.remove('cf-print-preview');
      delete document.body.dataset['printReady'];
    });
  }
}

function asEstimate({ bill, taxSummary, sums }: InvoicePrint): InvoicePrint {
  return estimateAsPrint({
    taxSummary, sums,
    estimate: {
      ...bill, id: 1, estimateNo: 'MAIN/E2627/000123', estimateDate: bill.invoiceDate, validUntil: '2026-12-26', status: 'OPEN',
      pieces: bill.lines.length, piecesSold: 0, createdAt: '2026-12-23T10:00:00Z', createdBy: 'Cashier', panNeededAbove: 200000, bills: [],
      seller: { name: bill.seller!.name!, legalName: bill.seller!.legalName, address: bill.seller!.address!, phone: bill.seller!.phone },
    },
  });
}

const NAMES = [
  'Bridal necklace set with matching jhumka earrings and maang tikka, antique Kundan finish',
  'Ring',
  'Mangalsutra, double line black beads with diamond-cut pendant',
  'Gold chain, Singapore pattern',
  'Kada (men), hollow with laser engraving on both sides of the band, extra heavy',
];

/** A plausible bill. Sums with Decimal, like everywhere else (dev data, but no float drift on the page). */
function fakeBill(o: { items: number; igst: boolean; gold: boolean; sample: boolean; void: boolean; copy: number }): InvoicePrint {
  const d = (v: string | number) => Decimal.from(v)!;
  const lines: Row[] = [];
  const sum = { gross: d(0), stone: d(0), net: d(0), metal: d(0), making: d(0), stones: d(0), discount: d(0), taxable: d(0), cgst: d(0), igst: d(0) };
  for (let i = 1; i <= o.items; i++) {
    const big = i % 7 === 1; // every 7th piece is a heavy one: lakh amounts up to 99,99,999.99
    const gross = big ? d('1234.567') : d(`${(i % 9) + 2}.${String(100 + i * 37).slice(-3)}`);
    const stone = i % 3 === 0 ? d('1.250') : d(0);
    const net = gross.minus(stone);
    const rate = d('7250.0000');
    const metal = big ? d('8950610.75') : net.times(rate).round(2);
    const making = big ? d('987654.32') : d(`${1500 + i * 10}.00`);
    const stones = stone.isZero() ? d(0) : d('2400.00');
    const discount = i % 4 === 0 ? d('500.00') : d(0);
    const taxable = big ? d('9999999.99') : metal.plus(making).plus(stones).minus(discount);
    const half = taxable.times(d('1.5')).div(d(100))!.round(2);
    const full = taxable.times(d(3)).div(d(100))!.round(2);
    lines.push({
      lineNo: i, tagNo: `NK${String(i).padStart(5, '0')}`, itemName: NAMES[(i - 1) % NAMES.length], purityName: '22K 916',
      huids: i % 2 === 1 ? 'AB12CD, EF34GH' : 'XY98ZW', hsnCode: i % 5 === 0 ? '7114' : '7113',
      grossWt: gross.toNumber(), stoneWt: stone.toNumber(), netWt: net.toNumber(), ratePerGram: rate.toNumber(),
      metalValue: metal.toNumber(), makingAmount: making.toNumber(), stoneAmount: stones.toNumber(), discountAmount: discount.toNumber(),
      taxableValue: taxable.toNumber(),
      cgstPercent: o.igst ? 0 : 1.5, sgstPercent: o.igst ? 0 : 1.5, igstPercent: o.igst ? 3 : 0,
      cgstAmount: o.igst ? 0 : half.toNumber(), sgstAmount: o.igst ? 0 : half.toNumber(), igstAmount: o.igst ? full.toNumber() : 0,
    });
    sum.gross = sum.gross.plus(gross); sum.stone = sum.stone.plus(stone); sum.net = sum.net.plus(net);
    sum.metal = sum.metal.plus(metal); sum.making = sum.making.plus(making); sum.stones = sum.stones.plus(stones);
    sum.discount = sum.discount.plus(discount); sum.taxable = sum.taxable.plus(taxable);
    sum.cgst = sum.cgst.plus(o.igst ? d(0) : half); sum.igst = sum.igst.plus(o.igst ? full : d(0));
  }
  const tax = o.igst ? sum.igst : sum.cgst.times(d(2));
  const invoice = sum.taxable.plus(tax);
  const oldGold = o.gold ? d('42310.50') : d(0);
  const net = invoice.minus(oldGold).round(0);
  const roundOff = net.minus(invoice.minus(oldGold));
  const bill: InvoiceDto = {
    id: 1, rowVersion: 3, status: o.void ? 'VOID' : 'POSTED', invoiceNo: 'MAIN/2627/000123', invoiceDate: '2026-12-23', partyId: 1,
    custName: 'Ramesh Bhagwandas Patel and Sons Jewellery Traders (Wholesale Division)', custPhone: '98765 43210',
    custAddress: '4th floor, Shanti Nagar Commercial Complex, Opp. Municipal Garden, Navrangpura\nAhmedabad - 380009',
    custStateCode: o.igst ? '27' : '24', custGstin: o.igst ? '27AAAAA0000A1Z5' : null,
    totals: {
      isInterState: o.igst, taxRuleVersion: o.sample ? 'v1-assumed' : 'v2',
      taxableTotal: sum.taxable.toNumber(), cgstTotal: o.igst ? 0 : sum.cgst.toNumber(), sgstTotal: o.igst ? 0 : sum.cgst.toNumber(),
      igstTotal: sum.igst.toNumber(), invoiceTotal: invoice.toNumber(), oldGoldTotal: oldGold.toNumber(), roundOff: roundOff.toNumber(),
      netPayable: net.toNumber(), paidTotal: net.toNumber(),
    },
    lines,
    oldGold: o.gold ? [
      { lineNo: 1, description: 'Old chain, broken clasp, customer\'s own (tested at counter)', grossWt: 10, lessWt: 0.2, netWt: 9.8,
        touchPercent: 91.6, fineWt: 8.977, ratePerGram: 4713.25, amount: 42310.5 },
    ] : [],
    payments: [
      { mode: 'CASH', amount: 50000, reference: null },
      { mode: 'UPI', amount: net.minus(d(50000)).toNumber(), reference: 'UTR 4321 8765 1122' },
    ],
    rateNotToday: false,
    seller: {
      name: 'Shree Ganesh Jewellers', legalName: 'Ganesh Gold and Diamonds Private Limited',
      address: '12 Mahatma Gandhi Road, Near Lal Darwaja Bus Stand\nAhmedabad - 380001', phone: '079 2640 0000',
      stateCode: '24', gstin: '24AAACG1234F1Z5', bisNo: 'HM/C-1234567890',
    },
  };
  const groups = new Map<string, { taxable: Decimal; tax: Decimal }>();
  for (const l of lines) {
    const g = groups.get(l['hsnCode'] as string) ?? { taxable: d(0), tax: d(0) };
    g.taxable = g.taxable.plus(d(l['taxableValue'] as number));
    g.tax = g.tax.plus(d((o.igst ? l['igstAmount'] : l['cgstAmount']) as number));
    groups.set(l['hsnCode'] as string, g);
  }
  return {
    copyNo: o.copy, bill,
    taxSummary: [...groups].map(([hsn, g]) => ({
      hsnCode: hsn, cgstPercent: o.igst ? 0 : 1.5, sgstPercent: o.igst ? 0 : 1.5, igstPercent: o.igst ? 3 : 0,
      taxableValue: g.taxable.toNumber(), cgstAmount: o.igst ? 0 : g.tax.toNumber(), sgstAmount: o.igst ? 0 : g.tax.toNumber(),
      igstAmount: o.igst ? g.tax.toNumber() : 0,
    })),
    sums: {
      pieces: o.items, grossWt: sum.gross.toNumber(), stoneWt: sum.stone.toNumber(), netWt: sum.net.toNumber(),
      metalValue: sum.metal.toNumber(), makingAmount: sum.making.toNumber(), stoneAmount: sum.stones.toNumber(),
      discountAmount: sum.discount.toNumber(), taxableValue: sum.taxable.toNumber(),
    },
  };
}

/** Every money total at 99,99,99,999.99 and the weight sums at 9,999.999: the widest figures the totals must fit. */
function widest(data: InvoicePrint): void {
  const money = 999999999.99; // 99,99,99,999.99
  const weight = 9999.999;
  Object.assign(data.sums, {
    grossWt: weight, stoneWt: weight, netWt: weight,
    metalValue: money, makingAmount: money, stoneAmount: money, discountAmount: money, taxableValue: money,
  });
  const t = data.bill.totals;
  Object.assign(t, {
    taxableTotal: money, invoiceTotal: money, netPayable: money, paidTotal: money,
    cgstTotal: t.isInterState ? 0 : money, sgstTotal: t.isInterState ? 0 : money, igstTotal: t.isInterState ? money : 0,
    oldGoldTotal: t.oldGoldTotal ? money : 0, roundOff: -0.49,
  });
  data.bill.payments = data.bill.payments.map((p) => ({ ...p, amount: money }));
  data.taxSummary = data.taxSummary.map((r) => ({
    ...r, taxableValue: money, cgstAmount: r.cgstAmount ? money : 0, sgstAmount: r.sgstAmount ? money : 0, igstAmount: r.igstAmount ? money : 0,
  }));
}
