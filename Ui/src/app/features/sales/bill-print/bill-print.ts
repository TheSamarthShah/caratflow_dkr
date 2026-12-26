import { NgTemplateOutlet } from '@angular/common';
import { Component, computed, input, ViewEncapsulation } from '@angular/core';
import { Decimal, formatNumber } from '@cf/ui/core';
import { MsgEnPipe } from '../../../shared/pipes/msg-en.pipe';
import { amountInWords } from './amount-in-words';
import { InvoicePrint, isSample, moneyText, PaperSize } from './print-model';

/**
 * A POSTED (or VOID) bill as a printed tax invoice, A4 portrait or A5 landscape (D18 "Printing").
 *
 * It shows only what the bill stored at POST (the print answer): no maths, no branch, party or category of today. The
 * only work here is FORMATTING: grouping, a fixed number of decimals, a sign in front of the round-off, the amount in
 * words. BillPrintService renders it into a host directly under <body> and calls window.print().
 *
 * ViewEncapsulation.None: the print rules must reach <html>, <body> and the @page rules, which an emulated
 * (component-scoped) stylesheet can't. Every selector starts with .bp, .cf-print-host or body.cf-printing, and the
 * stylesheet comes with this lazy chunk, so the initial bundle carries none of it.
 */
@Component({
  selector: 'app-bill-print',
  imports: [MsgEnPipe, NgTemplateOutlet],
  templateUrl: './bill-print.html',
  styleUrl: './bill-print.scss',
  encapsulation: ViewEncapsulation.None,
})
export class BillPrint {
  readonly data = input.required<InvoicePrint>();
  readonly size = input<PaperSize>('A4');

  readonly bill = computed(() => this.data().bill);
  readonly seller = computed(() => this.bill().seller!); // the service never prints a bill without one
  /** An estimate on the bill's sheet (D19): its number and last day, or null for a bill. */
  readonly estimate = computed(() => {
    const e = this.data().estimate;
    return e ? { no: e.no, validUntil: displayDate(e.validUntil) } : null;
  });
  /** An estimate is no tax invoice at all: its own band says more than "sample". */
  readonly sample = computed(() => !this.estimate() && isSample(this.bill().totals.taxRuleVersion));
  readonly isVoid = computed(() => this.bill().status === 'VOID');
  readonly interState = computed(() => this.bill().totals.isInterState);
  /** The seller's display name, and the legal name under it only when it says something else. */
  readonly showLegal = computed(() => !!this.seller().legalName && this.seller().legalName !== this.seller().name);
  readonly words = computed(() => amountInWords(moneyText(this.bill().totals.netPayable)));
  readonly date = computed(() => displayDate(this.bill().invoiceDate));

  readonly lines = computed(() => this.bill().lines.map((l) => ({
    lineNo: l['lineNo'] as number,
    item: [l['itemName'], l['purityName']].filter(Boolean).join(' · '),
    huids: (l['huids'] as string | null) ?? null,
    tagNo: l['tagNo'] as string,
    hsn: l['hsnCode'] as string,
    gross: weight(l['grossWt']), stone: weight(l['stoneWt']), net: weight(l['netWt']),
    rate: rate(l['ratePerGram']),
    metal: money(l['metalValue']), making: money(l['makingAmount']), stones: money(l['stoneAmount']),
    discount: money(l['discountAmount']), taxable: money(l['taxableValue']),
  })));

  readonly sums = computed(() => {
    const s = this.data().sums;
    return {
      pieces: s.pieces, gross: weight(s.grossWt), stone: weight(s.stoneWt), net: weight(s.netWt),
      metal: money(s.metalValue), making: money(s.makingAmount), stones: money(s.stoneAmount),
      discount: money(s.discountAmount), taxable: money(s.taxableValue),
    };
  });

  readonly taxRows = computed(() => this.data().taxSummary.map((r) => ({
    hsn: r.hsnCode, taxable: money(r.taxableValue),
    cgstPercent: percent(r.cgstPercent), cgst: money(r.cgstAmount),
    sgstPercent: percent(r.sgstPercent), sgst: money(r.sgstAmount),
    igstPercent: percent(r.igstPercent), igst: money(r.igstAmount),
  })));

  readonly oldGold = computed(() => this.bill().oldGold.map((o) => ({
    description: o['description'] as string,
    gross: weight(o['grossWt']), less: weight(o['lessWt']), net: weight(o['netWt']),
    touch: percent(o['touchPercent'] as number), fine: weight(o['fineWt']), rate: rate(o['ratePerGram']), amount: money(o['amount']),
  })));

  /** Never on an estimate, whatever the data says. */
  readonly payments = computed(() => (this.estimate() ? [] : this.bill().payments).map((p) => ({
    mode: p['mode'] as string, amount: money(p['amount']), reference: (p['reference'] as string | null) ?? null,
  })));

  /**
   * The rest on udhaar (D24): what was paid and what stayed due when the bill was made, and on a copy printed after money
   * came in, that money and what is due on that day. All four figures are the server's.
   */
  readonly account = computed(() => {
    const a = this.data().onAccount;
    if (!a) return null;
    return {
      paid: money(this.bill().totals.paidTotal), rest: money(a.rest),
      since: a.received ? { received: money(a.received), due: money(a.due), date: displayDate(a.asOf) } : null,
    };
  });

  readonly totals = computed(() => {
    const t = this.bill().totals;
    return {
      taxable: money(t.taxableTotal), cgst: money(t.cgstTotal), sgst: money(t.sgstTotal), igst: money(t.igstTotal),
      invoice: money(t.invoiceTotal), hasOldGold: t.oldGoldTotal !== 0, oldGold: money(t.oldGoldTotal),
      roundOff: signed(t.roundOff), net: money(t.netPayable),
    };
  });
}

const money = (v: unknown) => formatNumber(v, 2);
const weight = (v: unknown) => formatNumber(v, 3);
/** A rate per gram is stored with up to 4 decimals (D5): shown as stored, at least 2. Never rounded for display. */
const rate = (v: unknown) => formatNumber(v, Math.max(2, Decimal.from(v)?.fractionDigits() ?? 2));
/** 1.5 → "1.5", 3 → "3", 91.6 → "91.6": a percentage as stored. */
const percent = (v: number) => Decimal.from(v)?.toString() ?? '';
/** "+0.50", "-0.40", "0.00": which side of zero is a comparison, not arithmetic. */
function signed(v: number): string {
  const d = Decimal.from(v)!;
  return d.compare(Decimal.ZERO) > 0 ? `+${money(v)}` : money(v);
}
/** 'YYYY-MM-DD' (a business date) → 'dd/MM/yyyy', as text: no Date object, so no time zone can move it. */
function displayDate(iso: string): string {
  const [y, m, d] = iso.split('-');
  return `${d}/${m}/${y}`;
}
