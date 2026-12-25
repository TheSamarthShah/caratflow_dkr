import { afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, signal, untracked, viewChild } from '@angular/core';
import { MatIcon } from '@angular/material/icon';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { Decimal, FieldMessage } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfStatusBar } from '@cf/ui/shell';
import { SessionService } from '../../../../core/auth/session.service';
import { failureOf } from '../../../../core/data/api-failure';
import { MessageService } from '../../../../core/services/message.service';
import { MsgPipe } from '../../../../shared/pipes/msg.pipe';
import { LabelApi, LabelSettings } from '../label-api';
import { drawLabel, LabelFormat, PrinterSetup, TagLabel } from '../label-layout';
import { LabelPrintService } from '../label-print.service';
import { LabelPrinting } from '../label-printing';
import { LabelSheet } from '../label-sheet/label-sheet';
import { LABEL_PC, LABEL_PC_LAYOUT, LABEL_SHOP, LABEL_SHOP_LAYOUT } from './label-setup.defs';

type Row = Record<string, unknown>;

export const SETUP_KEYS = { save: 'F9', test: 'Ctrl+P' };

const PX_PER_MM = 96 / 25.4;
/** The room for the example inside its panel (label-setup.scss). */
const PREVIEW_PX = 114;

/** Typed numbers as they are; null when one is missing. */
const num = (v: unknown): number | null => Decimal.from(v)?.toNumber() ?? null;

/** The form's flat fields and the format's parts. */
const flat = (f: LabelFormat): Row => ({
  widthMm: f.widthMm, heightMm: f.heightMm,
  part1X: f.part1.x, part1Y: f.part1.y, part1W: f.part1.w, part1H: f.part1.h,
  part2X: f.part2.x, part2Y: f.part2.y, part2W: f.part2.w, part2H: f.part2.h,
});

/** A made-up piece for the preview, with everything a label can have. */
const SAMPLE: TagLabel = { tagId: 0, tagNo: 'RG00042', purityCode: 'AU916', grossWt: 12.345, stoneWt: 0.25, netWt: 12.095, huids: ['ABC123'], copyNo: 1 };

/**
 * Setting up labels (D26, stock.edit). Two halves on purpose: the label belongs to the shop and is stored on the server, the
 * printer belongs to this PC and stays in its browser. The test label prints what is on the screen, saved or not.
 */
@Component({
  selector: 'app-label-setup',
  imports: [CfBanner, CfForm, CfStatusBar, LabelSheet, MatIcon, MsgPipe],
  templateUrl: './label-setup.html',
  styleUrl: './label-setup.scss',
})
export class LabelSetup {
  private readonly api = inject(LabelApi);
  private readonly printer = inject(LabelPrintService);
  private readonly printing = inject(LabelPrinting);
  private readonly messages = inject(MessageService);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = SETUP_KEYS;
  readonly branch = inject(SessionService).session()?.branchName ?? '';
  readonly shopEntity = LABEL_SHOP;
  readonly shopLayout = LABEL_SHOP_LAYOUT;
  readonly pcEntity = LABEL_PC;
  readonly pcLayout = LABEL_PC_LAYOUT;

  readonly stored = signal<LabelSettings | null>(null);
  readonly initial = signal<Row>({});
  readonly value = signal<Row>({});
  readonly pcInitial = signal<Row>({});
  readonly pcValue = signal<Row>({});
  readonly busy = signal(false);
  readonly error = signal<string | null>(null);
  readonly saved = signal(false);
  readonly formMessages = signal<readonly FieldMessage[]>([]);
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['save', 'test']));

  readonly format = computed<LabelFormat | null>(() => {
    const v = this.value();
    const n = (field: string) => num(v[field]);
    const all = ['widthMm', 'heightMm', 'gapMm', 'part1X', 'part1Y', 'part1W', 'part1H', 'part2X', 'part2Y', 'part2W', 'part2H'];
    if (!v['preset'] || all.some((f) => n(f) === null)) return null;
    return {
      preset: String(v['preset']), widthMm: n('widthMm')!, heightMm: n('heightMm')!, gapMm: n('gapMm')!, part2Turned: v['part2Turned'] === true,
      part1: { x: n('part1X')!, y: n('part1Y')!, w: n('part1W')!, h: n('part1H')! },
      part2: { x: n('part2X')!, y: n('part2Y')!, w: n('part2W')!, h: n('part2H')! },
    };
  });
  readonly pc = computed<PrinterSetup>(() => {
    const v = this.pcValue();
    return { dpi: String(v['dpi']) === '300' ? 300 : 203, shiftXMm: num(v['shiftXMm']) ?? 0, shiftYMm: num(v['shiftYMm']) ?? 0 };
  });
  /** The label as it would print, without the shift: that is for the printer, not for the screen. */
  readonly preview = computed(() => {
    const f = this.format();
    // Half-typed sizes ("8" on the way to "81") would draw nonsense.
    if (!f || f.widthMm < 20 || f.heightMm < 8 || f.part1.w < 18 || f.part1.h < 8 || f.part2.w < 12 || f.part2.h < 8 || f.widthMm > 120 || f.heightMm > 80) return null;
    const name = String(this.value()['shopName'] ?? '').trim() || (this.stored()?.branchName ?? '');
    // At most two and a half times the real size, and always whole: PREVIEW_PX high, and as wide as a 1366 screen has room for.
    const zoom = Math.min(2.5, PREVIEW_PX / (f.heightMm * PX_PER_MM), 1280 / (f.widthMm * PX_PER_MM));
    return { format: f, zoom, drawings: [drawLabel(SAMPLE, f, name, { ...this.pc(), shiftXMm: 0, shiftYMm: 0 })] };
  });

  private readonly form = viewChild<CfForm>('form');
  private readonly pcForm = viewChild<CfForm>('pcForm');

  constructor() {
    const ready = computed(() => !this.busy() && !!this.stored());
    this.registry.register([
      { id: 'save', label: 'ACTION_SAVE', shortcut: this.keys.save, enabled: ready, run: () => this.save() },
      { id: 'test', label: 'LABEL_TEST', shortcut: this.keys.test, enabled: ready, run: () => this.test() },
    ], { destroyRef: inject(DestroyRef) });
    const printer = this.printer.printer();
    this.pcInitial.set({ ...printer, dpi: String(printer.dpi) });
    void this.load();

    // A ready-made size brings its own numbers; "own size" starts from the ones on the screen.
    const preset = computed(() => this.value()['preset']);
    effect(() => {
      const chosen = this.stored()?.presets.find((p) => p.preset === preset());
      if (chosen) untracked(() => this.form()?.set(flat(chosen), 'system'));
    });
  }

  private async load(): Promise<void> {
    try {
      this.show(await this.api.settings());
      // The form keeps this wish until its lazy editors have loaded.
      afterNextRender(() => this.form()?.focusFirst(), { injector: this.injector });
    } catch (error) {
      this.error.set(this.printing.failureText(error, 'LABEL_LOAD_FAILED'));
    }
  }

  private show(data: LabelSettings): void {
    this.stored.set(data);
    this.initial.set({ preset: data.format.preset, shopName: data.shopName, gapMm: data.format.gapMm, part2Turned: data.format.part2Turned, ...flat(data.format) });
  }

  /** False: a field is wrong, and the cursor is on it. */
  private async valid(): Promise<boolean> {
    for (const form of [this.form(), this.pcForm()]) {
      if (form && (!(await form.flush()) || !form.submit())) {
        form.focusFirstError();
        return false;
      }
    }
    return !!this.format();
  }

  private async save(): Promise<void> {
    this.saved.set(false);
    this.error.set(null);
    this.formMessages.set([]);
    if (!(await this.valid())) return;
    this.busy.set(true);
    try {
      const kept = this.printer.savePrinter(this.pc());
      this.show(await this.api.saveSettings({
        format: this.format()!, shopName: String(this.value()['shopName'] ?? '').trim() || null, rowVersion: this.stored()!.rowVersion,
      }));
      if (kept) this.saved.set(true);
      else this.error.set(this.messages.resolve('LABEL_PC_NOT_KEPT').text);
    } catch (error) {
      const atField = failureOf(error).messages.filter((m) => m.displayType === 'INLINE' && m.field);
      this.formMessages.set(atField);
      if (!atField.length) this.error.set(this.printing.failureText(error, 'LABEL_SAVE_UNKNOWN'));
    } finally {
      this.busy.set(false);
    }
  }

  /** Counts nothing and needs no server: its code says TEST. */
  private async test(): Promise<void> {
    if (await this.valid()) await this.printer.printTest(this.format()!, this.pc());
  }
}
