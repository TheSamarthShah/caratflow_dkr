import { DOCUMENT } from '@angular/common';
import { ApplicationRef, createComponent, EnvironmentInjector, inject, Injectable } from '@angular/core';
import { printNode } from '../../../shared/print-node';
import { LabelPrintAnswer } from './label-api';
import { Dpi, drawLabel, drawTestLabel, LabelDrawing, LabelFormat, PrinterSetup } from './label-layout';
import { LabelSheet } from './label-sheet/label-sheet';

const KEY = 'cf.label.printer';
/** A shift larger than this means that the size is wrong, not the position. */
export const MAX_SHIFT_MM = 5;

/** Prints labels through the browser, one per page (D26), and keeps this PC's printer settings. */
@Injectable({ providedIn: 'root' })
export class LabelPrintService {
  private readonly appRef = inject(ApplicationRef);
  private readonly injector = inject(EnvironmentInjector);
  private readonly document = inject(DOCUMENT);

  /** Dpi and shift belong to the printer beside this PC, not to the shop: another counter may have another printer. */
  printer(): PrinterSetup {
    try {
      const s = JSON.parse(this.document.defaultView?.localStorage.getItem(KEY) ?? '{}') as Partial<PrinterSetup>;
      return { dpi: (s.dpi === 300 ? 300 : 203) satisfies Dpi, shiftXMm: shift(s.shiftXMm), shiftYMm: shift(s.shiftYMm) };
    } catch {
      return { dpi: 203, shiftXMm: 0, shiftYMm: 0 }; // storage switched off, or not ours
    }
  }

  /** False: this browser keeps nothing. */
  savePrinter(setup: PrinterSetup): boolean {
    try {
      this.document.defaultView!.localStorage.setItem(KEY, JSON.stringify(setup));
      return true;
    } catch {
      return false;
    }
  }

  print(answer: LabelPrintAnswer): Promise<void> {
    const printer = this.printer();
    return this.open(answer.labels.map((l) => drawLabel(l, answer.format, answer.shopName, printer)), answer.format);
  }

  /** With the settings on the screen, saved or not. */
  printTest(format: LabelFormat, printer: PrinterSetup): Promise<void> {
    return this.open([drawTestLabel(format, printer)], format);
  }

  /** Resolves when the print dialog has closed. */
  private async open(drawings: readonly LabelDrawing[], format: LabelFormat): Promise<void> {
    const { node, destroy } = this.render(drawings, format);
    try {
      await printNode(node);
    } finally {
      destroy();
    }
  }

  /** The sheet and its page size. Also for the dev-only preview, which makes the PDFs. */
  render(drawings: readonly LabelDrawing[], format: LabelFormat): { node: HTMLElement; destroy: () => void } {
    // @page can't read CSS variables for its size, and an own size is only known now: so a <style> for as long as it prints.
    // The page is the label WITHOUT the gap: the printer finds the gap itself.
    const page = this.document.createElement('style');
    page.textContent = `@page { size: ${format.widthMm}mm ${format.heightMm}mm; margin: 0; } @media print { html, body { margin: 0 !important; padding: 0 !important; } }`;
    this.document.head.appendChild(page);
    // A component outside any template (as BillPrintService): never attached, because printNode prints a copy.
    const ref = createComponent(LabelSheet, { environmentInjector: this.injector });
    ref.setInput('drawings', drawings);
    ref.setInput('widthMm', format.widthMm);
    ref.setInput('heightMm', format.heightMm);
    this.appRef.attachView(ref.hostView);
    ref.changeDetectorRef.detectChanges();
    return {
      node: ref.location.nativeElement as HTMLElement,
      destroy: () => {
        page.remove();
        this.appRef.detachView(ref.hostView);
        ref.destroy();
      },
    };
  }
}

const shift = (v: unknown): number => (typeof v === 'number' && Math.abs(v) <= MAX_SHIFT_MM ? v : 0);
