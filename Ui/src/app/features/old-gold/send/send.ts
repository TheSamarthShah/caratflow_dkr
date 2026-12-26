import { afterNextRender, Component, computed, DestroyRef, inject, Injector, signal, viewChild } from '@angular/core';
import { Router } from '@angular/router';
import { keyHints, ScreenActionRegistry } from '@cf/ui/actions';
import { CF_KEYMAP, Decimal, formatNumber, RowKey } from '@cf/ui/core';
import { CfBanner } from '@cf/ui/feedback';
import { CfForm } from '@cf/ui/form';
import { CfGrid } from '@cf/ui/grid';
import { CfStatusBar } from '@cf/ui/shell';
import { CfConfirm } from '@cf/ui/templates';
import { failureOf, serverErrorText } from '../../../core/data/api-failure';
import { newUuid } from '../../../core/data/uuid';
import { MessageService } from '../../../core/services/message.service';
import { MsgPipe } from '../../../shared/pipes/msg.pipe';
import { OldGoldApi, OldGoldSafe, OldGoldSafeLot, OldGoldSendRequest } from '../old-gold-api';
import { SAFE_GRID, SEND_FORM, SEND_LAYOUT } from '../old-gold.defs';
import { OneWrite } from '../../../core/data/one-write';

type Row = Record<string, unknown>;
export const SEND_KEYS = { send: 'F9', all: 'Alt+A', retry: 'Alt+R' };

const dayNo = (iso: string): number => Date.parse(`${iso}T00:00:00Z`) / 86_400_000;

/**
 * Packets and bars out of the safe to a refiner, karigar or buyer (D22, step 2). Tick them (Space), pick who gets them, F9. The sums
 * are the second weighings', because that is what must come back. All or none: if one is gone meanwhile, nothing is sent.
 */
@Component({
  selector: 'app-old-gold-send',
  imports: [CfBanner, CfForm, CfGrid, CfStatusBar, MsgPipe],
  templateUrl: './send.html',
  styleUrl: './send.scss',
  host: { '(window:beforeunload)': 'onBeforeUnload($event)' },
})
export class OldGoldSend {
  private readonly api = inject(OldGoldApi);
  private readonly messages = inject(MessageService);
  private readonly router = inject(Router);
  private readonly confirm = inject(CfConfirm);
  private readonly injector = inject(Injector);
  readonly registry = inject(ScreenActionRegistry);
  readonly cfKeys = inject(CF_KEYMAP);
  readonly keys = SEND_KEYS;
  readonly entity = SEND_FORM;
  readonly layout = SEND_LAYOUT;
  readonly def = SAFE_GRID;

  readonly safe = signal<OldGoldSafe | null>(null);
  readonly rows = computed<readonly Row[]>(() => (this.safe()?.lots ?? []).map((l) => ({
    ...l, metal: this.text(`METAL_${l.metalType}`), what: l.bar ? this.text('OLD_GOLD_BAR') : l.description,
    marks: this.young(l) ? this.text('OLD_GOLD_YOUNG') : '',
  })));
  readonly selected = signal<readonly RowKey[]>([]);
  readonly value = signal<Row>({});
  readonly loading = signal(false);
  readonly write = new OneWrite<OldGoldSendRequest>(SEND_FORM.fields.map((f) => f.name), () => this.text('CASH_NO_ANSWER'));

  private readonly picked = computed(() => {
    const keys = new Set(this.selected());
    return (this.safe()?.lots ?? []).filter((l) => keys.has(l.id));
  });
  /** Exact sums of what is ticked. */
  readonly sums = computed(() => {
    const lots = this.picked();
    const sum = (of: (l: OldGoldSafeLot) => number, scale: number) =>
      formatNumber(lots.reduce((s, l) => s.plus(Decimal.from(of(l))!), Decimal.ZERO).toNumber(), scale);
    return { count: lots.length, gross: sum((l) => l.grossWt, 3), fine: sum((l) => l.fineWt, 3), amount: sum((l) => l.amount, 2) };
  });
  readonly youngCount = computed(() => this.picked().filter((l) => this.young(l)).length);
  readonly twoMetals = computed(() => new Set(this.picked().map((l) => l.metalType)).size > 1);
  readonly statusKeys = computed(() => keyHints(this.registry.actions(), ['retry', 'send', 'all', 'nextPart']));

  private batchKey = newUuid();
  private request = 0;
  private sent = false;
  private readonly form = viewChild.required<CfForm>('form');
  private readonly grid = viewChild<CfGrid>('grid');

  constructor() {
    const destroyRef = inject(DestroyRef);
    const free = computed(() => !this.write.locked());
    this.registry.register([
      { id: 'send', label: 'OLD_GOLD_SEND', shortcut: this.keys.send, enabled: free, run: () => this.send() },
      { id: 'all', label: 'OLD_GOLD_TICK_ALL', shortcut: this.keys.all, enabled: computed(() => free() && this.rows().length > 0), run: () => this.all() },
      { id: 'nextPart', label: 'ACTION_NEXT_PART', shortcut: this.cfKeys.nextPart, enabled: free, run: () => this.otherPart() },
      {
        id: 'retry', label: 'BILL_RETRY', shortcut: this.keys.retry, enabled: computed(() => !this.write.busy() && !!this.write.lost()),
        run: () => this.post(this.write.lost()!),
      },
    ], { destroyRef });
    destroyRef.onDestroy(() => this.request++);
    void this.load();
  }

  /** Its bill can still be voided by a customer who comes back; once it is melted, no more. */
  private young(l: OldGoldSafeLot): boolean {
    const s = this.safe()!;
    return !l.bar && dayNo(s.today) - dayNo(l.takenOn) < s.youngDays;
  }

  toggle(row: Row): void {
    const id = row['id'] as number;
    this.selected.update((keys) => (keys.includes(id) ? keys.filter((k) => k !== id) : [...keys, id]));
  }

  /** Every packet, or none when all are ticked already. */
  private all(): void {
    const ids = (this.safe()?.lots ?? []).map((l) => l.id);
    this.selected.set(this.selected().length === ids.length ? [] : ids);
  }

  private otherPart(): void {
    if (document.activeElement?.closest('[data-cf-part="safe"]')) this.form().focusFirst();
    else this.grid()?.focusFirst();
  }

  private async send(): Promise<void> {
    this.write.error.set(null);
    const lots = this.picked();
    if (!lots.length) return this.write.error.set(this.text('OLD_GOLD_TICK_SOME'));
    if (this.twoMetals()) return this.write.error.set(this.text('OLD_GOLD_ONE_METAL'));
    const form = this.form();
    if (!(await form.flush()) || !form.submit()) return void form.focusFirstError();
    const v = this.value();
    const line = (name: string) => (typeof v[name] === 'string' && (v[name] as string).trim() ? (v[name] as string).trim() : null);
    const body: OldGoldSendRequest = {
      batchKey: this.batchKey, partyId: v['partyId'] as number, lotIds: lots.map((l) => l.id), paperNo: line('paperNo'), note: line('note'),
    };
    if (!(await this.confirm.ask({
      title: 'OLD_GOLD_SEND_ASK', message: this.youngCount() ? 'OLD_GOLD_SEND_ASK_YOUNG' : 'OLD_GOLD_SEND_ASK_LINE', confirm: 'OLD_GOLD_SEND', cancel: 'BILL_BACK',
    }))) return;
    await this.post(body);
  }

  private async post(body: OldGoldSendRequest): Promise<void> {
    const stored = await this.write.run(body, (b) => this.api.send(b), (answer) => {
      this.sent = true;
      void this.router.navigate(['/old-gold/batches', answer.detail.batch.id], { replaceUrl: true });
    });
    // Refused: a packet may be gone from the safe, so the list as it is now. The ticks that are left stay.
    if (!stored && !this.write.lost()) await this.load();
  }

  private async load(): Promise<void> {
    const mine = ++this.request;
    this.loading.set(true);
    try {
      const safe = await this.api.safe();
      if (mine !== this.request) return;
      const first = !this.safe();
      this.safe.set(safe);
      const there = new Set<RowKey>(safe.lots.map((l) => l.id));
      this.selected.update((keys) => keys.filter((k) => there.has(k)));
      if (first) afterNextRender(() => this.grid()?.focusFirst(), { injector: this.injector });
    } catch (error) {
      if (mine !== this.request) return;
      const failure = failureOf(error);
      this.write.error.set(serverErrorText(failure) ?? (failure.messages.map((m) => m.text).join(' ') || this.text('CASH_NO_ANSWER')));
    } finally {
      if (mine === this.request) this.loading.set(false);
    }
  }

  hasUnsavedChanges(): boolean {
    return !this.sent && (this.write.locked() || this.selected().length > 0);
  }

  async mayLeave(): Promise<boolean> {
    if (!this.hasUnsavedChanges()) return true;
    if (!this.write.locked()) return this.confirm.discardChanges();
    return this.confirm.ask({ title: 'OLD_GOLD_SENT_UNKNOWN_TITLE', message: 'OLD_GOLD_SENT_UNKNOWN', confirm: 'BILL_LEAVE', cancel: 'BILL_STAY', danger: true });
  }

  onBeforeUnload(event: BeforeUnloadEvent): void {
    if (this.hasUnsavedChanges()) event.preventDefault();
  }

  private text(code: string, params?: Record<string, unknown>): string {
    return this.messages.resolve(code, params).text;
  }
}
