import { afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { Decimal, formatNumber } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfStatusBar } from '@cf/ui/shell';
import { CfConfirm } from '@cf/ui/templates';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { newUuid } from '../../../core/data/uuid';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { OldGoldApi, OldGoldBatchDetail, OldGoldOutcome, OldGoldResultRequest } from '../old-gold-api';
import { RESULT_FORM, RESULT_LAYOUT } from '../old-gold.defs';
import { OneWrite } from '../../../core/data/one-write';

type Row = Record<string, unknown>;
const PERCENT = Decimal.from('0.01')!;
export const BATCH_KEYS = { save: 'F9', retry: 'Alt+R' };

/**
 * One batch of old gold (D22, step 2): what went out, and what became of it. While it is out, a manager records the result once: a bar
 * came back, it was sold, or it came back as it was. The loss is the server's. A bar and packets that came back wait at the
 * counter to be weighed blind by somebody else.
 */
@Component({
  selector: 'app-old-gold-batch',
  imports: [CfBanner, CfForm, CfStatusBar, MsgPipe],
  templateUrl: './batch.html',
  styleUrl: './batch.scss',
  host: { '(window:beforeunload)': 'onBeforeUnload($event)' },
})
export class OldGoldBatchPage {
  readonly id = input.required<string>();

  private readonly api = inject(OldGoldApi);
  private readonly messages = inject(MessageService);
  private readonly confirm = inject(CfConfirm);
  private readonly injector = inject(Injector);
  private readonly canSend = inject(SessionService).can(Permission.oldGoldSend);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = BATCH_KEYS;
  readonly entity = RESULT_FORM;
  readonly layout = RESULT_LAYOUT;

  readonly detail = signal<OldGoldBatchDetail | null>(null);
  readonly value = signal<Row>({});
  readonly write = new OneWrite<OldGoldResultRequest>(RESULT_FORM.fields.map((f) => f.name), () => this.text('CASH_NO_ANSWER'));
  readonly open = computed(() => this.canSend && !!this.detail() && !this.detail()!.batch.outcome);

  readonly view = computed(() => {
    const d = this.detail();
    if (!d) return null;
    const b = d.batch;
    const wt = (v: number | null) => (v == null ? '–' : formatNumber(v, 3));
    const money = (v: number | null) => (v == null ? null : formatNumber(v, 2));
    return {
      no: b.batchNo, to: b.partyName, metal: this.text(`METAL_${b.metalType}`), sent: `${formatDateOnly(b.sentOn)} · ${b.sentBy}`, paper: b.paperNo, note: b.note,
      gross: wt(b.grossWt), fine: wt(b.fineWt), amount: money(b.amount),
      lots: d.lots.map((l) => ({ no: l.lotNo, day: formatDateOnly(l.takenOn), gross: wt(l.grossWt), fine: wt(l.fineWt), amount: money(l.amount) })),
      result: b.outcome && {
        outcome: this.text(`OLD_GOLD_OUTCOME_${b.outcome}`), who: `${formatDateOnly(b.doneOn!)} · ${b.doneBy}`, melted: b.outcome === 'MELTED', back: b.outcome === 'BACK',
        bar: wt(b.barWt), touch: wt(b.touchPercent), fineBack: wt(b.fineBackWt), loss: wt(b.lossWt), percent: b.lossPercent == null ? '–' : formatNumber(b.lossPercent, 2),
        charges: b.charges ? money(b.charges) : null, sale: money(b.saleAmount), paper: b.resultPaperNo, note: b.resultNote, barNo: b.barNo,
      },
    };
  });
  /** The loss while typing, for the eye: the server works it out again. */
  readonly preview = computed(() => {
    const v = this.value();
    const d = this.detail();
    const [bar, touch] = [Decimal.from(v['barWt']), Decimal.from(v['touchPercent'])];
    if (!d || v['outcome'] !== 'MELTED' || !bar || !touch) return null;
    const back = bar.times(touch).times(PERCENT).round(3); // exact, and rounded once, as the server does
    return { back: formatNumber(back.toNumber(), 3), loss: formatNumber(Decimal.from(d.batch.fineWt)!.minus(back).toNumber(), 3) };
  });
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['retry', 'save']));

  private resultKey = newUuid();
  private request = 0;
  private readonly form = viewChild<CfForm>('form');

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register([
      { id: 'save', label: 'OLD_GOLD_SAVE_RESULT', shortcut: this.keys.save, enabled: computed(() => this.open() && !this.write.locked()), run: () => this.save() },
      {
        id: 'retry', label: 'BILL_RETRY', shortcut: this.keys.retry, enabled: computed(() => !this.write.busy() && !!this.write.lost()),
        run: () => this.post(this.write.lost()!),
      },
    ], { destroyRef });
    destroyRef.onDestroy(() => this.request++);
    effect(() => {
      const id = Number(this.id());
      untracked(() => void this.load(id));
    });
  }

  private async save(): Promise<void> {
    const form = this.form()!;
    if (!(await form.flush()) || !form.submit()) return void form.focusFirstError();
    const v = this.value();
    const outcome = v['outcome'] as OldGoldOutcome;
    const exact = (name: string, scale: number, of?: OldGoldOutcome) => (of && of !== outcome ? null : Decimal.from(v[name])?.toString(scale) ?? null);
    const line = (name: string) => (typeof v[name] === 'string' && (v[name] as string).trim() ? (v[name] as string).trim() : null);
    const body: OldGoldResultRequest = {
      resultKey: this.resultKey, outcome, barWt: exact('barWt', 3, 'MELTED'), touchPercent: exact('touchPercent', 3, 'MELTED'),
      saleAmount: exact('saleAmount', 2, 'SOLD'), charges: exact('charges', 2), paperNo: line('paperNo'), note: line('note'),
    };
    if (!(await this.confirm.ask({ title: 'OLD_GOLD_RESULT_ASK', message: `OLD_GOLD_RESULT_ASK_${outcome}`, confirm: 'OLD_GOLD_SAVE_RESULT', cancel: 'BILL_BACK' }))) return;
    await this.post(body);
  }

  private async post(body: OldGoldResultRequest): Promise<void> {
    const id = Number(this.id());
    const stored = await this.write.run(body, (b) => this.api.finish(id, b), (answer) => {
      this.value.set({});
      this.detail.set(answer.detail);
    });
    if (!stored && !this.write.lost() && !this.write.inline().length) await this.load(id, true); // somebody was first: their result
  }

  private async load(id: number, keepError = false): Promise<void> {
    const mine = ++this.request;
    try {
      const detail = await this.api.batch(id);
      if (mine !== this.request) return;
      this.detail.set(detail);
      if (!keepError) this.write.error.set(null);
      afterNextRender(() => this.form()?.focusFirst(), { injector: this.injector });
    } catch {
      if (mine === this.request && !keepError) this.write.error.set(this.text('OLD_GOLD_BATCH_NOT_LOADED'));
    }
  }

  hasUnsavedChanges(): boolean {
    return this.write.locked() || (this.open() && ['barWt', 'touchPercent', 'saleAmount', 'charges', 'paperNo', 'note'].some((f) => this.value()[f] != null && this.value()[f] !== ''));
  }

  async mayLeave(): Promise<boolean> {
    if (!this.hasUnsavedChanges()) return true;
    if (!this.write.locked()) return this.confirm.discardChanges();
    return this.confirm.ask({ title: 'OLD_GOLD_RESULT_UNKNOWN_TITLE', message: 'OLD_GOLD_RESULT_UNKNOWN', confirm: 'BILL_LEAVE', cancel: 'BILL_STAY', danger: true });
  }

  onBeforeUnload(event: BeforeUnloadEvent): void {
    if (this.hasUnsavedChanges()) event.preventDefault();
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}
