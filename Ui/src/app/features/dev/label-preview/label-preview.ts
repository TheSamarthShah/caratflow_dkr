import { Component, DestroyRef, inject, OnInit } from '@angular/core';
import { ActivatedRoute } from '@angular/router';
import { Dpi, drawLabel, drawTestLabel, LabelFormat, PrinterSetup, TagLabel } from '../../stock/label/label-layout';
import { LabelPrintService } from '../../stock/label/label-print.service';

/** Like TagLabelFormats on the server. */
const FORMATS: Record<string, LabelFormat> = {
  '100X15': format('100X15', 100, 15, 30),
  '81X12': format('81X12', 81, 12, 27.5),
  '66X10': format('66X10', 66, 10, 20),
};

/**
 * Dev only (/dev/labels, isDevMode): puts MADE-UP labels on the page the way a real print does (same drawing, sheet and @page),
 * so headless Chrome can print them to PDF. Query: size=100X15|81X12|66X10, dpi=203|300, items=N, test=1 (the test label).
 * Nothing here talks to the API. Sets body[data-print-ready] once the labels are in place.
 */
@Component({ selector: 'app-label-preview', template: '' })
export class LabelPreview implements OnInit {
  private readonly query = inject(ActivatedRoute).snapshot.queryParamMap;
  private readonly printer = inject(LabelPrintService);
  private readonly destroyRef = inject(DestroyRef);

  ngOnInit() {
    const label = FORMATS[this.query.get('size') ?? ''] ?? FORMATS['81X12'];
    const setup: PrinterSetup = { dpi: (this.query.get('dpi') === '300' ? 300 : 203) satisfies Dpi, shiftXMm: 0, shiftYMm: 0 };
    const drawings = this.query.get('test') === '1'
      ? [drawTestLabel(label, setup)]
      : Array.from({ length: Number(this.query.get('items') ?? 4) }, (_, i) => drawLabel(piece(i), label, 'Shree Ganesh Jewellers', setup));
    const { node, destroy } = this.printer.render(drawings, label);
    // What printNode does, without the dialog.
    const host = document.createElement('div');
    host.className = 'cf-print-host';
    host.append(node);
    document.body.append(host);
    document.body.classList.add('cf-printing');
    document.body.dataset['printReady'] = 'true';
    this.destroyRef.onDestroy(() => {
      destroy();
      host.remove();
      document.body.classList.remove('cf-printing');
      delete document.body.dataset['printReady'];
    });
  }
}

function format(preset: string, widthMm: number, heightMm: number, part: number): LabelFormat {
  const side = (x: number) => ({ x, y: 0, w: part, h: heightMm });
  return { preset, widthMm, heightMm, gapMm: 3, part1: side(0), part2: side(part), part2Turned: false };
}

/** The plain one, the widest one, no stone and no HUID, and a long number. */
function piece(i: number): TagLabel {
  const base = { tagId: i, copyNo: 1 };
  switch (i % 4) {
    case 0: return { ...base, tagNo: `RG${String(42 + i).padStart(5, '0')}`, purityCode: 'AU916', grossWt: 12.345, stoneWt: 0.25, netWt: 12.095, huids: ['ABC123'] };
    case 1: return { ...base, tagNo: `NK${String(99990 + (i % 10)).padStart(5, '0')}`, purityCode: 'AU916', grossWt: 1234.567, stoneWt: 123.456, netWt: 1111.111, huids: ['WMWM88', 'WMWM89', 'WMWM90'] };
    case 2: return { ...base, tagNo: 'CH00007', purityCode: 'AG925', grossWt: 8, stoneWt: 0, netWt: 8, huids: [] };
    default: return { ...base, tagNo: 'BRACE1234567', purityCode: 'AU750', grossWt: 45.6, stoneWt: 1.2, netWt: 44.4, huids: ['QWE987', 'QWE988'] };
  }
}
