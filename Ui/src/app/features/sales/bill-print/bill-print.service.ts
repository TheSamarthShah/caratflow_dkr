import { DOCUMENT } from '@angular/common';
import { ApplicationRef, createComponent, EnvironmentInjector, inject, Injectable } from '@angular/core';
import { MessageService } from '../../../core/services/message.service';
// `import type` is erased at compile time: the class is only named as a type here, so it stays in its lazy chunk.
import type { BillPrint } from './bill-print';
import { InvoicePrint, PaperSize } from './print-model';

const SIZE_KEY = 'cf.print.size';

/**
 * Prints a bill the server already answered (D18 "Printing"). Not a new tab: it would have no access token, and the app
 * frame (100dvh, overflow hidden) would cut the page in this one. So the BillPrint component is rendered into a host
 * directly under <body>, the print CSS hides everything else, window.print() opens the dialog, and the host goes away
 * on `afterprint`.
 *
 * Root-provided but only imported by the counter, so it lands in the sales chunk; BillPrint itself is a separate lazy
 * chunk, loaded on the first print.
 */
@Injectable({ providedIn: 'root' })
export class BillPrintService {
  private readonly appRef = inject(ApplicationRef);
  private readonly injector = inject(EnvironmentInjector);
  private readonly document = inject(DOCUMENT);
  private readonly messages = inject(MessageService);

  /** The paper this browser printed on last (A4 portrait or A5 landscape). Remembered per browser, not per user. */
  size(): PaperSize {
    return this.storage()?.getItem(SIZE_KEY) === 'A5' ? 'A5' : 'A4';
  }

  setSize(size: PaperSize): void {
    this.storage()?.setItem(SIZE_KEY, size);
  }

  /**
   * Loads the print page's chunk (once). The counter calls it BEFORE asking the server for a copy: a chunk that can't
   * load (connection lost, or a new release removed the old file) must fail before a copy is counted, not after.
   * A failed load is forgotten, so the next print tries again instead of repeating the same rejection.
   */
  load(): Promise<typeof BillPrint> {
    this.page ??= this.importPage().then(
      (m) => m.BillPrint,
      (error: unknown) => {
        this.page = null;
        throw error;
      },
    );
    return this.page;
  }

  private page: Promise<typeof BillPrint> | null = null;
  // A dynamic import() is its own chunk: the print page costs the counter nothing until the first print. A field, so
  // a spec can make it fail.
  private importPage = () => import('./bill-print');

  /** Resolves when the print dialog has closed and the page is gone again. */
  async print(data: InvoicePrint, size = this.size()): Promise<void> {
    const unmount = await this.mount(data, size);
    const view = this.document.defaultView!;
    await new Promise<void>((resolve) => {
      let done = false;
      const finish = () => {
        if (done) return;
        done = true;
        view.removeEventListener('afterprint', finish);
        unmount();
        resolve();
      };
      view.addEventListener('afterprint', finish);
      // Chrome: print() blocks until the dialog closes and fires afterprint. A browser whose print() returns at once
      // fires afterprint later; one that never fires it is caught by the timer, so the counter can't stay locked.
      view.print();
      view.setTimeout(finish, 1000);
    });
  }

  /**
   * Puts the page under <body> exactly as a print sees it (host, body.cf-printing, the margin-box texts) and returns
   * the function that takes it all away again. print() uses it around window.print(); the dev-only preview
   * (/dev/bill-print) uses it so headless Chrome can make real PDFs of the same page.
   */
  async mount(data: InvoicePrint, size: PaperSize): Promise<() => void> {
    const BillPrint = await this.load();
    const doc = this.document;
    const root = doc.documentElement;
    const host = doc.createElement('div');
    host.className = 'cf-print-host';
    doc.body.appendChild(host);

    // createComponent + attachView: a component outside any template, still checked by the app (zoneless:
    // detectChanges renders it now, synchronously, before print()).
    const ref = createComponent(BillPrint, { environmentInjector: this.injector, hostElement: host });
    ref.setInput('data', data);
    ref.setInput('size', size);
    this.appRef.attachView(ref.hostView);
    ref.changeDetectorRef.detectChanges();

    // The page-margin boxes read these (see bill-print.scss): a CSS string, so JSON.stringify quotes and escapes it.
    root.style.setProperty('--cf-print-doc', JSON.stringify(data.estimate?.no ?? data.bill.invoiceNo ?? ''));
    root.style.setProperty('--cf-print-page', JSON.stringify(this.messages.resolveEnglish('PRINT_PAGE')));
    await doc.fonts?.ready; // a font still loading would print in the fallback font
    doc.body.classList.add('cf-printing');

    return () => {
      doc.body.classList.remove('cf-printing');
      root.style.removeProperty('--cf-print-doc');
      root.style.removeProperty('--cf-print-page');
      this.appRef.detachView(ref.hostView);
      ref.destroy();
      host.remove();
    };
  }

  private storage(): Storage | null {
    try {
      return this.document.defaultView?.localStorage ?? null;
    } catch {
      return null; // storage switched off: A4 every time
    }
  }
}
