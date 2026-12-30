import { afterNextRender, Component, computed, DestroyRef, effect, inject, Injector, input, signal, untracked, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP } from '@cf/ui/core';
import { formatDateOnly } from '@cf/ui/editors';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfStatusBar } from '@cf/ui/shell';
import { Permission } from '../../../core/auth/permissions';
import { SessionService } from '../../../core/auth/session.service';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { istTime } from '../../../core/data/ist-time';
import { OneWrite } from '../../../core/data/one-write';
import { newUuid } from '../../../core/data/uuid';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { CORRECT_FORM, CORRECT_LAYOUT } from '../../udhaar/udhaar.defs';
import { money } from '../../udhaar/udhaar-text';
import { MoneyBack, MoneyBackAnswer, PurchaseApi } from '../purchase-api';
import { supplierBalance } from '../supplier-text';

type Row = Record<string, unknown>;
export const MONEY_BACK_VIEW_KEYS = { takeBack: 'Alt+X', send: 'F9', account: 'Alt+U' };

/** Money back from a supplier as stored (D27 step 3). No paper: the supplier's own voucher is the proof. Alt+X takes a mistake back whole. */
@Component({
  selector: 'app-money-back-view',
  imports: [CfBanner, CfForm, CfStatusBar, MsgPipe],
  templateUrl: './money-back-view.html',
  styleUrl: '../pay/pay.scss',
})
export class MoneyBackView {
  readonly id = input.required<string>();

  private readonly api = inject(PurchaseApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly keys = MONEY_BACK_VIEW_KEYS;
  readonly mayReturn = inject(SessionService).can(Permission.purchaseReturn);
  readonly entity = CORRECT_FORM;
  readonly layout = CORRECT_LAYOUT;

  readonly doc = signal<MoneyBack | null>(null);
  readonly error = signal<string | null>(null);
  readonly notice = signal<string | null>(null);
  readonly takingBack = signal(false);
  readonly note = signal<Row>({});
  /** Without an answer the form stays locked and F9 sends the same correction again, with the same key. */
  readonly write = new OneWrite<{ saveKey: string; note: string }>(['note'], () => this.text('BILL_NO_ANSWER'));
  readonly canTakeBack = computed(() => this.mayReturn && !!this.doc() && !this.doc()!.correctsNo && !this.doc()!.correctedByNo && !this.takingBack());
  readonly view = computed(() => {
    const d = this.doc();
    if (!d) return null;
    return {
      no: d.moneyBackNo, supplier: d.supplierName, day: formatDateOnly(d.day), amount: money(d.amount), mode: `PAY_MODE_${d.mode}`, reference: d.reference,
      cheque: d.chequeDate && this.text('SUPPLIER_CHEQUE_DATED', { day: formatDateOnly(d.chequeDate) }), note: d.note, by: `${d.createdBy} · ${istTime(d.createdAt)}`,
      after: this.text('SUPPLIER_AFTER', { balance: supplierBalance(d.balanceAfter, this.text) }),
      mark: d.correctsNo ? this.text('SUPPLIER_TAKES_BACK', { no: d.correctsNo }) : d.correctedByNo ? this.text('SUPPLIER_TAKEN_BACK_BY', { no: d.correctedByNo }) : null,
    };
  });
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), this.takingBack() ? ['sendBack', 'cancelBack'] : ['account', ...(this.canTakeBack() ? ['takeBack'] : [])]));

  private saveKey = newUuid();
  private request = 0;
  private readonly form = viewChild<CfForm>('form');

  constructor() {
    const destroyRef = inject(DestroyRef);
    this.registry.register([
      {
        id: 'account', label: 'SUPPLIER_ACCOUNT_TITLE', shortcut: this.keys.account, enabled: computed(() => !!this.doc() && !this.takingBack()),
        run: () => { void this.router.navigate(['/purchases/accounts', this.doc()!.supplierId]); },
      },
      { id: 'takeBack', label: 'SUPPLIER_TAKE_BACK', shortcut: this.keys.takeBack, enabled: this.canTakeBack, run: () => this.start() },
      { id: 'sendBack', label: 'SUPPLIER_TAKE_BACK', shortcut: this.keys.send, enabled: computed(() => this.takingBack() && !this.write.busy()), run: () => this.takeBack() },
      { id: 'cancelBack', label: 'BILL_BACK', shortcut: inject(CF_KEYMAP).cancel, enabled: computed(() => this.takingBack() && !this.write.locked()), run: () => this.takingBack.set(false) },
    ], { destroyRef });
    destroyRef.onDestroy(() => this.request++);
    effect(() => {
      const id = Number(this.id());
      untracked(() => void this.load(id));
    });
  }

  private async load(id: number): Promise<void> {
    const mine = ++this.request;
    this.error.set(null);
    this.takingBack.set(false);
    this.saveKey = newUuid();
    this.notice.set((history.state as { moneyBackDifferent?: unknown } | null)?.moneyBackDifferent === true ? this.text('MONEY_BACK_DIFFERENT') : null);
    try {
      const doc = await this.api.moneyBack(id);
      if (mine === this.request) this.doc.set(doc);
    } catch (error) {
      if (mine !== this.request) return;
      this.doc.set(null);
      const failure = failureOf(error);
      this.error.set(serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('BILL_NO_ANSWER')));
    }
  }

  private start(): void {
    this.note.set({});
    this.write.error.set(null);
    this.write.inline.set([]);
    this.takingBack.set(true);
    afterNextRender(() => this.form()?.focusFirst(), { injector: this.injector });
  }

  private async takeBack(): Promise<void> {
    let body = this.write.lost();
    if (!body) {
      const form = this.form()!;
      if (!(await form.flush()) || !form.submit()) return void form.focusFirstError();
      body = { saveKey: this.saveKey, note: String(this.note()['note']).trim() };
    }
    const id = this.doc()!.id;
    let answer: MoneyBackAnswer | null = null;
    if (await this.write.run(body, (b) => this.api.takeMoneyBackBack(id, b), (a) => { answer = a; })) {
      const { moneyBack, different } = answer!;
      return void this.router.navigate(['/purchases/money-back', moneyBack.id], { state: { moneyBackDifferent: different } });
    }
    if (this.write.lost() || this.write.inline().length) return;
    const reason = this.write.error(); // most likely it was already taken back: show it as it is now, with the reason
    await this.load(id);
    this.error.set(reason);
  }

  private readonly text = (code: string, params?: Record<string, unknown>): string => this.messages.resolve(code, params).text;
}
